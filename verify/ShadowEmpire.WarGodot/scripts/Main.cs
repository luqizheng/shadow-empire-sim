// Main.cs · 界河 · 回合节奏与输入
//
// 这里做的唯一一件事：**决定什么时候让世界走一步**。
// 模拟本身不知道"回合"这个概念（引擎只有 tick），所以整套回合制度只活在这一个文件里。
//
// 三个相位：
//
//     待令  →  时钟**冻结**。你想多久都行，随便改四个兵的持续指令。
//              （冻的是"不调用 Step()"，不是给引擎发暂停 —— 引擎里没这回事）
//     结算  →  世界推进 Rules.TurnLength 刻，每刻 120ms。玩家和 AI 的指令
//              在**同一批**里结算，逐刻兑现。
//     终局  →  有胜负了。
//
// 一个刻都不能多走：Step() 只在 _Process 里按固定节拍调，帧率高低不影响推进量。

using System;
using System.Collections.Generic;
using Godot;
using ShadowEmpire.WarCore;
using Side = ShadowEmpire.WarCore.Side;

namespace ShadowEmpire.WarGodot
{
    public partial class Main : Node2D
    {
        /// <summary>一个刻的播放时长。纯表现参数，不进模拟。</summary>
        private const float TickSeconds = 0.12f;

        private Battle _sim;
        private BoardView _board;
        private HudView _hud;

        private int _selected = -1;
        private int _turn = 1;
        private int _ticksThisTurn;

        private bool _inputOpen = true;
        private bool _finished;
        private bool _fastForward;

        private float _tickTimer;
        private bool _pendingAnim;
        private float _animT;

        private string _hint = "";

        /// <summary>自检：跑若干刻后截一张图存盘并退出。给冒烟测试用，不影响正常玩法。</summary>
        private int _shotAfterTicks = -1;
        private string _shotPath;
        private bool _shotAuto;
        private int _shotTurns;
        private bool _shotDone;

        public override void _Ready()
        {
            ParseUserArgs();

            Art.ReportMissing();
            NewBattle(1937);

            _board = new BoardView { Sim = _sim, Position = new Vector2(8, 26) };
            AddChild(_board);

            _hud = new HudView { Sim = _sim, Position = Vector2.Zero };
            AddChild(_hud);
        }

        /// <summary>
        /// 自检开关，两条通道：
        ///   命令行  <c>godot --path . -- --shot 14 &lt;输出路径&gt; --auto</c>
        ///   环境变量  <c>JIEHE_SHOT=14</c> <c>JIEHE_SHOT_PATH=…</c> <c>JIEHE_SHOT_AUTO=1</c>
        /// 环境变量是**兜底**：Windows 上经由 .NET 启动时用户参数经常传不进来，
        /// 两条通道任一命中即可，命中后在日志里明说走的是哪条。
        /// <c>--auto</c> 会替玩家下简单推进令并自动交令，好让截图里是一场打起来的仗。
        /// </summary>
        private void ParseUserArgs()
        {
            string[] args = OS.GetCmdlineUserArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--shot" && i + 1 < args.Length && int.TryParse(args[i + 1], out int n))
                {
                    _shotAfterTicks = n;
                    i++;
                }
                else if (args[i] == "--auto") _shotAuto = true;
                else if (_shotPath == null) _shotPath = args[i];
            }
            if (_shotAfterTicks >= 0) _shotSource = $"命令行（{string.Join(" ", args)}）";

            if (_shotAfterTicks < 0)
            {
                string v = OS.GetEnvironment("JIEHE_SHOT");
                if (!string.IsNullOrEmpty(v) && int.TryParse(v, out int envN))
                {
                    _shotAfterTicks = envN;
                    _shotPath = OS.GetEnvironment("JIEHE_SHOT_PATH");
                    _shotAuto = OS.GetEnvironment("JIEHE_SHOT_AUTO") == "1";
                    _shotSource = "环境变量 JIEHE_SHOT";
                }
            }

            if (_shotAfterTicks >= 0) GD.Print($"[界河] 自检模式：{_shotSource}，跑到 t={_shotAfterTicks} 存图后退出");
        }

        private string _shotSource = "";

        private void NewBattle(int seed)
        {
            _sim = new Battle(seed, 22, 8, humanPlayer: true);
            _selected = FirstLiving(0);
            _turn = 1;
            _ticksThisTurn = 0;
            _inputOpen = true;
            _finished = false;
            _pendingAnim = false;
            _tickTimer = 0f;
            _hint = "点自己的兵选中它，再点地图或按 WASD 给它下推进令。空格交令。";
        }

        // ==================================================================
        // 主循环 —— 节奏的唯一来源
        // ==================================================================

        public override void _Process(double delta)
        {
            if (_shotAfterTicks >= 0) { RunShotMode(); return; }

            if (_pendingAnim && !_fastForward)
            {
                _animT += (float)delta;
                _board.Alpha = Mathf.Clamp(_animT / TickSeconds, 0f, 1f);
                if (_animT >= TickSeconds) _pendingAnim = false;
                Redraw();
                return;
            }

            if (!_inputOpen && !_finished)
            {
                _tickTimer += (float)delta;
                // 一帧最多推进一步：帧率再怎么掉，模拟推进量也是被节拍锁死的
                if (_tickTimer >= TickSeconds)
                {
                    _tickTimer -= TickSeconds;
                    StepOnce();
                }
            }

            Redraw();
        }

        /// <summary>自检：不开动画硬推若干刻，截一张图存盘，退出。</summary>
        private void RunShotMode()
        {
            if (_shotDone) return;

            if (_shotAuto && _inputOpen && _turn > _shotTurns)
            {
                _shotTurns = _turn;
                AutoOrder();
                _inputOpen = false;
                _ticksThisTurn = 0;
            }

            for (int guard = 0; guard < 4 && !_finished; guard++)
            {
                StepOnce();
                _board.Alpha = 1f;
                _board.Anims.Clear();
                _board.Flashes.Clear();
                if (_finished || _sim.Tick >= _shotAfterTicks) break;
            }

            Redraw();

            if (_sim.Tick < _shotAfterTicks && !_finished) return;

            _shotDone = true;
            SaveShot();
        }

        /// <summary>替玩家下令：全员朝界河推进。</summary>
        private void AutoOrder()
        {
            for (int i = 0; i < _sim.AllUnits.Count; i++)
            {
                var u = _sim.AllUnits[i];
                if (u.Side != Side.Player || !u.Alive) continue;
                u.StanceSchema = Schema.March;
                u.StancePayload = Payload.Step(1, 0);
            }
            _hint = "（自检模式：全员东进）";
        }

        private void SaveShot()
        {
            var img = GetViewport().GetTexture().GetImage();
            string path = string.IsNullOrEmpty(_shotPath)
                ? "res://shot.png"
                : _shotPath;

            var err = img.SavePng(path);
            GD.Print(err == Error.Ok
                ? $"[界河] 截图已存：{path}（t={_sim.Tick} 回合={_turn} {_sim.Result}）"
                : $"[界河] 截图失败：{err} → {path}");

            GetTree().Quit(err == Error.Ok ? 0 : 1);
        }

        private void StepOnce()
        {
            var before = Snapshot();

            _sim.Step();

            var after = Snapshot();
            _board.Anims = BuildAnims(before, after);
            _board.Flashes = BuildFlashes(before, after);
            _board.Alpha = _fastForward ? 1f : 0f;

            _pendingAnim = !_fastForward;
            _animT = 0f;

            _ticksThisTurn++;
            if (_ticksThisTurn >= Rules.TurnLength || _sim.Result != Outcome.Undecided)
            {
                _ticksThisTurn = 0;
                _turn++;
                // 时钟停在这里，直到玩家再交一次令
                _inputOpen = true;
                _hint = "这一回合走完了。看看你听到的，再下令。";
            }

            if (_sim.Result != Outcome.Undecided)
            {
                _finished = true;
                _board.Anims.Clear();
                _board.Flashes.Clear();
            }
        }

        private Dictionary<int, int[]> Snapshot()
        {
            var map = new Dictionary<int, int[]>();
            for (int i = 0; i < _sim.AllUnits.Count; i++)
            {
                var u = _sim.AllUnits[i];
                map[u.NumberId] = new[] { u.X, u.Y, u.Hp };
            }
            return map;
        }

        private static Dictionary<int, int[]> BuildAnims(Dictionary<int, int[]> before, Dictionary<int, int[]> after)
        {
            var anims = new Dictionary<int, int[]>();
            foreach (var kv in after)
            {
                if (!before.TryGetValue(kv.Key, out var b)) continue;
                if (b[0] == kv.Value[0] && b[1] == kv.Value[1]) continue;
                anims[kv.Key] = new[] { b[0], b[1], kv.Value[0], kv.Value[1] };
            }
            return anims;
        }

        /// <summary>谁挨了打、谁倒了 —— 战棋里这是唯一的即时反馈，必须显眼。</summary>
        private static Dictionary<int, string> BuildFlashes(Dictionary<int, int[]> before, Dictionary<int, int[]> after)
        {
            var flash = new Dictionary<int, string>();
            foreach (var kv in after)
            {
                if (!before.TryGetValue(kv.Key, out var b)) continue;
                int d = kv.Value[2] - b[2];
                if (d < 0) flash[kv.Key] = "-" + (-d);
                else if (d == 0 && kv.Value[2] <= 0) flash[kv.Key] = "×";
            }
            return flash;
        }

        private void Redraw()
        {
            if (_board != null)
            {
                _board.SelectedNumberId = _selected;
                _board.QueueRedraw();
            }
            if (_hud != null)
            {
                _hud.SelectedNumberId = _selected;
                _hud.TurnNumber = _turn;
                _hud.InputOpen = _inputOpen;
                _hud.Hint = _hint;
                _hud.ResultLine = _sim.ResultLine;
                _hud.QueueRedraw();
            }
        }

        // ==================================================================
        // 输入 —— 只在待令相位生效
        // ==================================================================

        public override void _UnhandledInput(InputEvent @event)
        {
            if (@event is InputEventKey k && k.Pressed && !k.Echo)
            {
                if (k.Keycode == Key.R) { NewBattle(_sim.Seed); return; }
                if (k.Keycode == Key.F) { _fastForward = !_fastForward; return; }
            }

            if (_finished || !_inputOpen) return;

            if (@event is InputEventMouseButton mb && mb.Pressed)
            {
                var local = _board.ToLocal(mb.Position);
                if (!_board.TryPickTile(local, out int x, out int y)) return;

                var u = _board.UnitAt(x, y);
                if (mb.ButtonIndex == MouseButton.Right)
                {
                    if (u != null && u.Side == Side.Player) SetBrace(u);
                    return;
                }
                if (mb.ButtonIndex != MouseButton.Left) return;

                if (u != null && u.Side == Side.Player)
                {
                    _selected = u.NumberId;
                    _hint = $"{u.Name} 选中。点地图或按 WASD 让它推进；右键让它原地整备。";
                    return;
                }

                var cur = Selected();
                if (cur == null) return;
                int dx = Math.Sign(x - cur.X), dy = Math.Sign(y - cur.Y);
                if (dx == 0 && dy == 0) return;
                SetMarch(cur, dx, dy);
                return;
            }

            if (@event is InputEventKey key && key.Pressed && !key.Echo)
            {
                var cur = Selected();
                int dx, dy;

                switch (key.Keycode)
                {
                    case Key.Tab: _selected = NextLiving(_selected); return;
                    case Key.Space:
                    case Key.Enter:
                        _inputOpen = false;   // 交令 —— 世界开始走
                        _hint = "";
                        _board.Anims.Clear();
                        return;
                    case Key.A: case Key.Left: dx = -1; dy = 0; break;
                    case Key.D: case Key.Right: dx = 1; dy = 0; break;
                    case Key.W: case Key.Up: dx = 0; dy = -1; break;
                    case Key.S: case Key.Down: dx = 0; dy = 1; break;
                    case Key.B:
                        if (cur != null) SetBrace(cur);
                        return;
                    default: return;
                }

                if (cur != null) SetMarch(cur, dx, dy);
            }
        }

        // ------------------------------------------------------------------

        private void SetMarch(Unit u, int dx, int dy)
        {
            u.StanceSchema = Schema.March;
            u.StancePayload = Payload.Step(dx, dy);
            string dir = (dx > 0 ? "东" : dx < 0 ? "西" : "") + (dy > 0 ? "南" : dy < 0 ? "北" : "");
            _hint = $"{u.Name} 转向{(dir == "" ? "原地" : dir)}，每刻自动走，直到你改它为止。";
        }

        private void SetBrace(Unit u)
        {
            u.StanceSchema = Schema.Brace;
            u.StancePayload = "";
            _hint = $"{u.Name} 原地整备（士气回升）——停的是【它】，不是这盘棋。";
        }

        private Unit Selected()
        {
            for (int i = 0; i < _sim.AllUnits.Count; i++)
            {
                var u = _sim.AllUnits[i];
                if (u.NumberId == _selected && u.Alive) return u;
            }
            return null;
        }

        private int FirstLiving(int from)
        {
            return NextLiving(from < 0 ? -1 : from);
        }

        private int NextLiving(int from)
        {
            var mine = new List<Unit>();
            for (int i = 0; i < _sim.AllUnits.Count; i++)
                if (_sim.AllUnits[i].Side == Side.Player) mine.Add(_sim.AllUnits[i]);
            mine.Sort((a, b) => a.NumberId.CompareTo(b.NumberId));
            if (mine.Count == 0) return -1;

            for (int k = 1; k <= mine.Count; k++)
            {
                var u = mine[((from % mine.Count) + k + mine.Count) % mine.Count];
                if (u.Alive) return u.NumberId;
            }
            return from;
        }
    }
}

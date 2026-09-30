// Roles.cs · 煤山那一夜 · 名录与剧本
//
// 这份文件是 demo 的「全部游戏内容」：谁、在哪、多大渗透度、他听到消息会做什么。
// 引擎对此一无所知——它只认 listenerId 字符串、ListenerTier 档位、EventSkeleton
// 里的 EventType / Secrecy / Geo 三样东西。
//
// 剧本（Step）的三段式：
//   When     —— 触发门：这个角色听到过什么，才会起这个念（纯读自己的感知账本）
//   LeadDays —— 决策 → 兑现的时滞（内廷一天，外省三两日，兵事一鼓作气）
//   Secrecy  —— 这件事本身有多机密（决定谁能收到、走什么渠道、路上多久）
//
// 最后一步 Terminal = true 的事件一旦落地，整个模拟收卷。

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Demo.CoalHill
{
    /// <summary>十二个 listener（主体名即 listenerId）。</summary>
    internal static class Roles
    {
        public const string Wang = "王承恩";        // 司礼监秉笔 · 京师 · 档4
        public const string Shenji = "曹变蛟";      // 神机营提督 · 京师 · 档3
        public const string Shoufu = "魏藻德";      // 内阁首辅 · 京师 · 档2
        public const string Bingbu = "张遇春";      // 兵部尚书 · 京师 · 档2
        public const string DashunSpy = "大顺内应"; // 京师内应太监 · 档4
        public const string QingSpy = "清国耳目";   // 伪内监 · 京师 · 档4
        public const string Wusangui = "吴三桂";    // 宁远总兵 · 宁远 · 档3
        public const string Dashun = "闯营中枢";    // 西安 · 档3
        public const string Qing = "沈阳朝廷";      // 沈阳 · 档3
        public const string Jiangnan = "江南士绅";  // 苏州 · 档2
        public const string Nanjing = "南京宗室";   // 南京 · 档2
        public const string Liumin = "河南流民";    // 汝州 · 档0

        /// <summary>
        /// 名册（登记序）。**这是唯一的名单来源** —— Court.Build 登记 listener、
        /// 剧本路径体检都从它取，避免同一份名单散落在两处。
        /// </summary>
        public static string[] All()
        {
            return new[]
            {
                Wang, DashunSpy, QingSpy, Shenji,
                Shoufu, Bingbu, Wusangui, Dashun,
                Qing, Jiangnan, Nanjing, Liumin,
            };
        }
    }

    /// <summary>事件类型（EventSkeleton.EventType）。剧本的通用词表。</summary>
    internal static class Beats
    {
        public const string EmperorDies = "帝崩";
        public const string SealDeath = "秘不发丧";
        public const string CourtTalk = "廷议密商";
        public const string Martyr = "殉国";
        public const string GateShut = "京营封门";
        public const string CapitalRiot = "京师大哗";
        public const string MutinyCry = "京营鼓噪";
        public const string GuardFlee = "神机营溃";
        public const string MoveSouth = "廷议南迁";
        public const string OfficersYield = "百官迎降";
        public const string BoardEmpty = "兵部空堂";
        public const string OpenGate = "开城迎驾";
        public const string SpyToWest = "京师密报";
        public const string InsiderPact = "内应约期";
        public const string InsiderOpen = "内应开门";
        public const string SpyToNorth = "辽东密报";
        public const string QingPact = "清朝约降";
        public const string QingPlan = "清议入关";
        public const string QingReady = "八旗待命";
        public const string QingEnvoy = "清使责关";
        public const string QingEnter = "清军入关";
        public const string NingyuanHold = "宁远按兵";
        public const string NingyuanMourn = "宁远发丧";
        public const string NingdongWithdraw = "宁东撤兵";
        public const string ShanhaiOpen = "山海关开关";
        public const string DashunThrone = "大顺定鼎";
        public const string DashunEdict = "讨贼檄文";
        public const string ThreeColumns = "三路东征";
        public const string DashunEnter = "大顺入京";
        public const string JiangnanWait = "江南观望";
        public const string GentryFlee = "士绅避地";
        public const string JiangnanYield = "江南迎降";
        public const string NanjingArm = "南京备武";
        public const string Hongguang = "弘光立国";
        public const string LookNorth = "北望中原";
        public const string RumorBrewing = "流民讹传";
        public const string MobGathers = "流民聚众";
        public const string RefugeesNorth = "流民北走";
    }

    /// <summary>一条剧本条目。</summary>
    internal sealed class Step
    {
        public string Key;
        public string EventType;
        public string Place;
        public string Title;
        public int LeadDays = 1;
        public int Secrecy;
        public Effect[] Effects;

        /// <summary>
        /// 触发门。返回 null = 还不该起这个念；
        /// 返回一条 Learned = 该起念了，并**顺带给出促成它的那条情报**——
        /// 这条情报会成为决议的因果指针，因果链才不会张冠李戴。
        /// </summary>
        public Func<CourtAgent, Learned> Trigger;

        public ConditionSet Conditions;
        public bool Terminal;

        public static Step Make(string key, string eventType, string place, string title,
            int leadDays, int secrecy, Func<CourtAgent, Learned> Trigger, Effect[] effects,
            ConditionSet Conditions = null, bool terminal = false)
        {
            return new Step
            {
                Key = key,
                EventType = eventType,
                Place = place,
                Title = title,
                LeadDays = leadDays,
                Secrecy = secrecy,
                Trigger = Trigger,
                Effects = effects,
                Conditions = Conditions,
                Terminal = terminal,
            };
        }
    }

    /// <summary>全部剧本。</summary>
    internal static class Script
    {
        private static readonly Dictionary<string, List<Step>> Map =
            new Dictionary<string, List<Step>>();

        static Script()
        {
            Put(Roles.Wang, WangScript());
            Put(Roles.Shenji, ShenjiScript());
            Put(Roles.Shoufu, ShoufuScript());
            Put(Roles.Bingbu, BingbuScript());
            Put(Roles.DashunSpy, DashunSpyScript());
            Put(Roles.QingSpy, QingSpyScript());
            Put(Roles.Wusangui, WusanguiScript());
            Put(Roles.Dashun, DashunScript());
            Put(Roles.Qing, QingScript());
            Put(Roles.Jiangnan, JiangnanScript());
            Put(Roles.Nanjing, NanjingScript());
            Put(Roles.Liumin, LiuminScript());
        }

        private static void Put(string role, List<Step> steps)
        {
            Map[role] = steps;
        }

        public static List<Step> For(string role)
        {
            List<Step> steps;
            return Map.TryGetValue(role, out steps) ? steps : new List<Step>();
        }

        // ====================================================================
        // 王承恩 · 司礼监秉笔（档4 · 亲见者 · 一切的源头）
        // ====================================================================

        private static List<Step> WangScript()
        {
            return new List<Step>
            {
                Step.Make("wang.seal", Beats.SealDeath, Geography.Capital,
                    "帝既宾天，秘不发丧：移棺后山，阖宫缟素，禁一切消息出宫城",
                    1, 3,
                    On(Beats.EmperorDies),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -4),
                        new Effect("beijing", FactionField.Fear, +10),
                        new Effect("beijing", FactionField.Plot, +5),
                    }),

                Step.Make("wang.convene", Beats.CourtTalk, Geography.Capital,
                    "召内阁、兵部、六科于坤道，议后事于无声处",
                    2, 3,
                    On(Beats.SealDeath),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -3),
                        new Effect("beijing", FactionField.Plot, +8),
                    }),

                Step.Make("wang.martyr", Beats.Martyr, Geography.Capital,
                    "承恩随驾殉国，头触丹墀而死，宫人始知大丧",
                    3, 0,
                    On(Beats.CourtTalk),
                    new[]
                    {
                        new Effect("beijing", FactionField.Morale, +12),
                        new Effect("beijing", FactionField.Fear, +8),
                        new Effect("beijing", FactionField.Plot, -10),
                    }),
            };
        }

        // ====================================================================
        // 曹变蛟 · 神机营提督（档3 · 京营 · 先抢后溃）
        // ====================================================================

        private static List<Step> ShenjiScript()
        {
            return new List<Step>
            {
                Step.Make("cao.shut", Beats.GateShut, Geography.Capital,
                    "神机营封九门，围内库自守，不发一矢",
                    1, 2,
                    On(Beats.SealDeath),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, +8),
                        new Effect("beijing", FactionField.Troops, +5),
                        new Effect("beijing", FactionField.Coin, -5),
                    },
                    Conditions: Cond("京师秩序 ≥ 55", "entities.beijing.Order", ConditionOp.Gte, 45,
                        "京师秩序尚存，方能封门以乱")),

                Step.Make("cao.loot", Beats.CapitalRiot, Geography.Capital,
                    "神机营夜取内库，金银尽入营中，京城自此大哗",
                    2, 0,
                    On(Beats.GateShut),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -28),
                        new Effect("beijing", FactionField.Coin, -35),
                        new Effect("beijing", FactionField.Troops, -20),
                        new Effect("beijing", FactionField.Fear, +25),
                        new Effect("henan", FactionField.Fear, +12),
                    }),

                Step.Make("cao.cry", Beats.MutinyCry, Geography.Capital,
                    "军士鼓噪索饷，转掠市肆，巷陌无人",
                    2, 0,
                    On(Beats.CapitalRiot),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -18),
                        new Effect("beijing", FactionField.Morale, -12),
                        new Effect("beijing", FactionField.Fear, +20),
                    }),

                Step.Make("cao.flee", Beats.GuardFlee, Geography.Capital,
                    "神机营夜开西华门，将士溃散，多降闯军",
                    2, 0,
                    OnLast(Beats.MutinyCry, Beats.ThreeColumns),
                    new[]
                    {
                        new Effect("beijing", FactionField.Troops, -25),
                        new Effect("beijing", FactionField.Order, -10),
                    }),
            };
        }

        // ====================================================================
        // 魏藻德 · 内阁首辅（档2 · 文枢 · 最先议南迁，也最先跑）
        // ====================================================================

        private static List<Step> ShoufuScript()
        {
            return new List<Step>
            {
                Step.Make("wei.council", Beats.MoveSouth, Geography.Capital,
                    "廷议：新君人选未定，且议南迁、监国、夹缝之策",
                    2, 2,
                    On(Beats.SealDeath),
                    new[]
                    {
                        new Effect("beijing", FactionField.Plot, +10),
                        new Effect("beijing", FactionField.Fear, +6),
                    }),

                // 这一条演示**条件系统**：南迁之议要「京师秩序 ≥ 50」才立得住，
                // 而大哗之后秩序早已崩了 —— 决议会被引擎判为不满足并当场撤下。
                Step.Make("wei.south", Beats.MoveSouth, Geography.Capital,
                    "魏藻德倡言南迁南京，奉太子以行",
                    2, 1,
                    On(Beats.CapitalRiot),
                    new[]
                    {
                        new Effect("beijing", FactionField.Plot, +6),
                    },
                    Conditions: CondOrder("京师秩序 ≥ 50", FactionField.Order, "beijing", 50,
                        "京师秩序 ≥ 50，南迁之议方能立于朝堂")),

                Step.Make("wei.yield", Beats.OfficersYield, Geography.Capital,
                    "首辅率百官出迎，跪迎大顺，士节尽丧",
                    2, 0,
                    On(Beats.DashunEnter),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -20),
                        new Effect("beijing", FactionField.Morale, -10),
                        new Effect("beijing", FactionField.Plot, -20),
                    }),
            };
        }

        // ====================================================================
        // 张遇春 · 兵部尚书（档2 · 武枢）
        // ====================================================================

        private static List<Step> BingbuScript()
        {
            return new List<Step>
            {
                Step.Make("zhang.lock", Beats.OpenGate, Geography.Capital,
                    "兵部移文京营，九门一律闭锁，毋得启钥",
                    1, 2,
                    On(Beats.SealDeath),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, +10),
                        new Effect("beijing", FactionField.Troops, +8),
                    }),

                Step.Make("zhang.empty", Beats.BoardEmpty, Geography.Capital,
                    "请饷不应，部院空堂，符节付之流水",
                    2, 1,
                    On(Beats.MutinyCry),
                    new[]
                    {
                        new Effect("beijing", FactionField.Coin, -10),
                        new Effect("beijing", FactionField.Order, -8),
                        new Effect("beijing", FactionField.Fear, +10),
                    }),

                Step.Make("zhang.open", Beats.OpenGate, Geography.Capital,
                    "奉诏开城迎驾，新主入城",
                    1, 0,
                    On(Beats.OfficersYield),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -8),
                    }),
            };
        }

        // ====================================================================
        // 大顺内应 · 京师（档4 · 闯军内线）
        // ====================================================================

        private static List<Step> DashunSpyScript()
        {
            return new List<Step>
            {
                Step.Make("spy.west", Beats.SpyToWest, Geography.Capital,
                    "死士昼夜兼程，驰报西安闯营：京城破了",
                    1, 2,
                    On(Beats.EmperorDies),
                    new[]
                    {
                        new Effect("xian", FactionField.Plot, +20),
                        new Effect("xian", FactionField.Fear, -6),
                    }),

                Step.Make("spy.pact", Beats.InsiderPact, Geography.Capital,
                    "阴结阉宦，约降宫中，以三声炮为约",
                    2, 2,
                    On(Beats.SpyToWest),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -5),
                        new Effect("beijing", FactionField.Fear, +10),
                    }),

                Step.Make("spy.open", Beats.InsiderOpen, Geography.Capital,
                    "内应开神机门，火炮三响，迎大顺骑兵",
                    1, 0,
                    OnLast(Beats.InsiderPact, Beats.ThreeColumns),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -18),
                        new Effect("beijing", FactionField.Fear, +20),
                    }),
            };
        }

        // ====================================================================
        // 清国耳目 · 京师（档4 · 满洲内线）
        // ====================================================================

        private static List<Step> QingSpyScript()
        {
            return new List<Step>
            {
                Step.Make("qspy.north", Beats.SpyToNorth, Geography.Capital,
                    "边关耳目探得京中大变，星夜驰报沈阳",
                    1, 2,
                    On(Beats.EmperorDies),
                    new[]
                    {
                        new Effect("shenyang", FactionField.Plot, +18),
                    }),

                Step.Make("qspy.pact", Beats.QingPact, Geography.Capital,
                    "阴结内监，约为内应，许以重赏",
                    3, 2,
                    On(Beats.SpyToNorth),
                    new[]
                    {
                        new Effect("shenyang", FactionField.Plot, +10),
                        new Effect("beijing", FactionField.Fear, +8),
                    }),
            };
        }

        // ====================================================================
        // 吴三桂 · 宁远总兵（档3 · 关门 · 首鼠两端）
        // ====================================================================

        private static List<Step> WusanguiScript()
        {
            return new List<Step>
            {
                Step.Make("wu.hold", Beats.NingyuanHold, Geography.Ningyuan,
                    "闭关自守，按兵观变，不奉诏，亦不举义",
                    1, 2,
                    On(Beats.CapitalRiot),
                    new[]
                    {
                        new Effect("ningyuan", FactionField.Order, +5),
                        new Effect("ningyuan", FactionField.Plot, +6),
                    }),

                Step.Make("wu.mourn", Beats.NingyuanMourn, Geography.Ningyuan,
                    "缟素发丧，率将士三日哭，颇饰忠厚",
                    3, 1,
                    On(Beats.ThreeColumns),
                    new[]
                    {
                        new Effect("ningyuan", FactionField.Plot, +10),
                        new Effect("ningyuan", FactionField.Morale, +8),
                    }),

                Step.Make("wu.withdraw", Beats.NingdongWithdraw, Geography.Ningyuan,
                    "尽收宁东之兵入关，遣使北面乞援",
                    2, 1,
                    On(Beats.DashunEnter),
                    new[]
                    {
                        new Effect("ningyuan", FactionField.Troops, -15),
                        new Effect("ningyuan", FactionField.Fear, +15),
                    }),

                // 注意：开关不是终局 —— 它只是把最后一棒交给沈阳。
                // 全场收在「清师入关」那一天。
                Step.Make("wu.open", Beats.ShanhaiOpen, Geography.Ningyuan,
                    "山海关开关，乞师讨贼，迎清师入关",
                    2, 0,
                    OnLast(Beats.QingEnvoy, Beats.DashunEnter),
                    new[]
                    {
                        new Effect("ningyuan", FactionField.Plot, +20),
                        new Effect("ningyuan", FactionField.Fear, +10),
                        new Effect("beijing", FactionField.Fear, +20),
                    }),
            };
        }

        // ====================================================================
        // 闯营中枢 · 西安（档3）
        // ====================================================================

        private static List<Step> DashunScript()
        {
            return new List<Step>
            {
                Step.Make("dashun.throne", Beats.DashunThrone, Geography.Xian,
                    "李自成称帝于西安，建国号曰大顺，改元永昌",
                    2, 0,
                    On(Beats.SpyToWest),
                    new[]
                    {
                        new Effect("xian", FactionField.Plot, +25),
                        new Effect("xian", FactionField.Morale, +10),
                        new Effect("xian", FactionField.Coin, +10),
                    }),

                Step.Make("dashun.edict", Beats.DashunEdict, Geography.Xian,
                    "檄文传天下：除苛政、均田赋、免徭役",
                    2, 0,
                    On(Beats.DashunThrone),
                    new[]
                    {
                        new Effect("jiangnan", FactionField.Morale, +6),
                        new Effect("nanjing", FactionField.Fear, +10),
                        new Effect("henan", FactionField.Morale, +12),
                    }),

                Step.Make("dashun.march", Beats.ThreeColumns, Geography.Xian,
                    "分兵三路东征：自太原、洛阳、真定并进",
                    2, 0,
                    On(Beats.CapitalRiot),
                    new[]
                    {
                        new Effect("beijing", FactionField.Fear, +25),
                        new Effect("henan", FactionField.Fear, +20),
                        new Effect("ningyuan", FactionField.Fear, +15),
                        new Effect("ningyuan", FactionField.Troops, -10),
                    }),

                Step.Make("dashun.enter", Beats.DashunEnter, Geography.Capital,
                    "大顺军入北京，暂缓称王，以观变",
                    3, 0,
                    OnAfter(Beats.ThreeColumns, Beats.InsiderOpen, Beats.OfficersYield,
                        Beats.GuardFlee),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -22),
                        new Effect("beijing", FactionField.Coin, -30),
                        new Effect("beijing", FactionField.Plot, +20),
                    }),
            };
        }

        // ====================================================================
        // 沈阳朝廷（档3 · 满洲 · 全场最沉得住气的一个）
        // ====================================================================

        private static List<Step> QingScript()
        {
            return new List<Step>
            {
                Step.Make("qing.plan", Beats.QingPlan, Geography.Shenyang,
                    "称天行健，议入关之策，曰：待其自溃",
                    2, 2,
                    On(Beats.SpyToNorth),
                    new[]
                    {
                        new Effect("shenyang", FactionField.Plot, +10),
                    }),

                Step.Make("qing.ready", Beats.QingReady, Geography.Shenyang,
                    "八旗整队于辽河以内，牧马待时",
                    3, 2,
                    On(Beats.QingPlan),
                    new[]
                    {
                        new Effect("shenyang", FactionField.Troops, +15),
                    }),

                Step.Make("qing.envoy", Beats.QingEnvoy, Geography.Shenyang,
                    "遣使责吴三桂：开关纳我，否则自取",
                    1, 1,
                    OnLast(Beats.DashunEnter, Beats.QingReady),
                    new[]
                    {
                        new Effect("ningyuan", FactionField.Plot, +10),
                        new Effect("ningyuan", FactionField.Fear, +12),
                    }),

                Step.Make("qing.enter", Beats.QingEnter, Geography.Ningyuan,
                    "清师逾山海关而入，故明之局，就此终了",
                    1, 0,
                    OnLast(Beats.ShanhaiOpen, Beats.QingReady),
                    new[]
                    {
                        new Effect("beijing", FactionField.Order, -25),
                        new Effect("beijing", FactionField.Fear, +20),
                        new Effect("ningyuan", FactionField.Troops, -20),
                        new Effect("shenyang", FactionField.Plot, +20),
                    },
                    terminal: true),
            };
        }

        // ====================================================================
        // 江南士绅（档2）
        // ====================================================================

        private static List<Step> JiangnanScript()
        {
            return new List<Step>
            {
                Step.Make("jiang.wait", Beats.JiangnanWait, Geography.Suzhou,
                    "缙绅闭门观望，捐输停罢，田宅日加价",
                    3, 1,
                    On(Beats.CapitalRiot),
                    new[]
                    {
                        new Effect("jiangnan", FactionField.Coin, -12),
                        new Effect("jiangnan", FactionField.Plot, +5),
                    }),

                Step.Make("jiang.flee", Beats.GentryFlee, Geography.Suzhou,
                    "士绅携资走避于海船，江南大扰",
                    3, 1,
                    On(Beats.ThreeColumns),
                    new[]
                    {
                        new Effect("jiangnan", FactionField.Coin, -20),
                        new Effect("jiangnan", FactionField.Morale, -10),
                        new Effect("jiangnan", FactionField.Fear, +15),
                    }),

                Step.Make("jiang.yield", Beats.JiangnanYield, Geography.Suzhou,
                    "江南迎降，州县归附新朝，仓廪照旧而税倍之",
                    3, 0,
                    On(Beats.DashunEnter),
                    new[]
                    {
                        new Effect("jiangnan", FactionField.Order, -12),
                        new Effect("jiangnan", FactionField.Morale, -8),
                        new Effect("beijing", FactionField.Coin, +15),
                    }),
            };
        }

        // ====================================================================
        // 南京宗室（档2）
        // ====================================================================

        private static List<Step> NanjingScript()
        {
            return new List<Step>
            {
                Step.Make("nan.arm", Beats.NanjingArm, Geography.Nanjing,
                    "南京备武，议立新君，谓国资不可一日无君",
                    3, 2,
                    On(Beats.CapitalRiot),
                    new[]
                    {
                        new Effect("nanjing", FactionField.Plot, +15),
                        new Effect("nanjing", FactionField.Troops, +8),
                    }),

                Step.Make("nan.crown", Beats.Hongguang, Geography.Nanjing,
                    "南京立潞王为帝，改元弘光，江北残局赖此一脉",
                    3, 0,
                    On(Beats.DashunEnter),
                    new[]
                    {
                        new Effect("nanjing", FactionField.Plot, +20),
                        new Effect("nanjing", FactionField.Morale, +10),
                        new Effect("jiangnan", FactionField.Fear, +10),
                    }),

                Step.Make("nan.look", Beats.LookNorth, Geography.Nanjing,
                    "北望中原流涕，恨不能飞渡黄河",
                    3, 1,
                    On(Beats.Hongguang),
                    new[]
                    {
                        new Effect("nanjing", FactionField.Morale, +5),
                        new Effect("nanjing", FactionField.Fear, +6),
                    }),
            };
        }

        // ====================================================================
        // 河南流民（档0 · 谣言的放大器）
        // ====================================================================

        private static List<Step> LiuminScript()
        {
            return new List<Step>
            {
                // 档0 的保真乘子 0.45：口耳的 0.62 再打对折 ≈ 0.28 —— 落进「谣传」档，
                // 听到的已经是另一个故事（见 Chronicle.Rumour）。
                Step.Make("liu.rumor", Beats.RumorBrewing, Geography.Ruzhou,
                    "饥民相传：皇后被弑，京师大屠，天下已无朝廷",
                    1, 0,
                    On(Beats.CapitalRiot),
                    new[]
                    {
                        new Effect("henan", FactionField.Fear, +25),
                        new Effect("henan", FactionField.Morale, -10),
                        new Effect("henan", FactionField.Order, -10),
                    }),

                Step.Make("liu.mob", Beats.MobGathers, Geography.Ruzhou,
                    "聚众掠粮，道殣相望，驿路断绝",
                    2, 0,
                    On(Beats.RumorBrewing),
                    new[]
                    {
                        new Effect("henan", FactionField.Order, -25),
                        new Effect("henan", FactionField.Morale, -12),
                        new Effect("henan", FactionField.Fear, +20),
                        new Effect("beijing", FactionField.Morale, -8),
                    }),

                Step.Make("liu.north", Beats.RefugeesNorth, Geography.Ruzhou,
                    "流民北走塞外，为人向导道路",
                    3, 1,
                    On(Beats.ThreeColumns),
                    new[]
                    {
                        new Effect("ningyuan", FactionField.Troops, +10),
                        new Effect("ningyuan", FactionField.Fear, +12),
                        new Effect("henan", FactionField.Morale, +5),
                    }),
            };
        }

        // ====================================================================
        // 条件小工具
        // ====================================================================

        /// <summary>听说某件事才起念，因果指针就是那一条情报。</summary>
        private static Func<CourtAgent, Learned> On(string beat)
        {
            return a => a.First(beat);
        }

        /// <summary>几件事全都听说了才起念，因果指针取其中最后听到的那条。</summary>
        private static Func<CourtAgent, Learned> OnLast(params string[] beats)
        {
            return a =>
            {
                Learned last = null;
                for (int i = 0; i < beats.Length; i++)
                {
                    Learned l = a.First(beats[i]);
                    if (l == null) return null;                 // 必须全都听过
                    if (last == null || l.Tick > last.Tick) last = l;
                }
                return last;
            };
        }

        /// <summary>先听说 head，再听说 anyOf 里任意一件。</summary>
        private static Func<CourtAgent, Learned> OnAfter(string head, params string[] anyOf)
        {
            return a =>
            {
                Learned last = a.First(head);
                if (last == null) return null;
                for (int i = 0; i < anyOf.Length; i++)
                {
                    Learned l = a.First(anyOf[i]);
                    if (l != null && l.Tick > last.Tick) last = l;
                }
                return last;
            };
        }

        private static ConditionSet Cond(string id, string path, ConditionOp op,
            double operand, string note)
        {
            // 条件 id 会原样写进引擎的世界史（PendingCancelled 节点），
            // 所以这里给的是一句人话，议而未决时直接印出来。
            return new ConditionSet
            {
                Mode = ConditionMode.All,
                Conditions = new List<ICondition>
                {
                    new Condition(id, path, op, operand) { Note = note },
                },
            };
        }

        /// <summary>
        /// 强类型条件 —— CLAUDE.md「新增条件 = 新增一个 ICondition 实现类」的推荐写法。
        ///
        /// <para>
        /// 字段在这里是 <see cref="FieldKey{T}"/> 而不是字符串：IDE 补全、
        /// F12 跳定义、重命名跟随、拼错编译不过。
        /// 谓词与路径式写法 <c>entities.beijing.Order &gt;= 50</c> 完全等价，
        /// 因此本 demo 改造前后的运行输出**逐字节一致**（可用 seed 1644 比对）。
        /// </para>
        /// </summary>
        private static ConditionSet CondOrder(string id, FieldKey<FactionState> field,
            string factionId, double threshold, string note)
        {
            return new ConditionSet
            {
                Mode = ConditionMode.All,
                Conditions = new List<ICondition>
                {
                    new FactionAtLeast(id, field, factionId, threshold, note),
                },
            };
        }

        /// <summary>
        /// 「某势力某字段 ≥ 门槛」。纯函数、不消耗 PRNG、不改 ctx
        /// —— 与引擎对所有 <see cref="ICondition"/> 实现的求值纪律一致。
        /// </summary>
        private sealed class FactionAtLeast : ICondition
        {
            private readonly FieldKey<FactionState> _field;
            private readonly string _factionId;
            private readonly double _threshold;
            private readonly string _note;

            public FactionAtLeast(string id, FieldKey<FactionState> field, string factionId,
                double threshold, string note)
            {
                Id = id;
                _field = field;
                _factionId = factionId;
                _threshold = threshold;
                _note = note;
            }

            public string Id { get; private set; }

            public string Describe() { return _note; }

            public bool IsMatch(WorldContext ctx)
            {
                double v;
                return ctx.TryGet(_field, _factionId, out v) && v >= _threshold;
            }
        }
    }
}

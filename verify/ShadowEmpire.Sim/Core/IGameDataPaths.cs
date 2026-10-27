using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 游戏数据路径解析契约（2026-09-20 引擎/游戏解耦）。
    ///
    /// <para>
    /// <b>为什么需要这个接口：</b>解耦前，引擎常量 <c>SeedLoader.DefaultSeedPath</c>
    /// 硬编码了 <c>"sim/seed/world_v0.6.json"</c> 这类路径，服务器层甚至从 CWD
    /// 向上查找 repo root。这使引擎**知道游戏仓库长什么样**，是本次解耦要消除的核心耦合。
    /// </para>
    ///
    /// <para>
    /// <b>解耦后的规则：</b>引擎不持有任何路径常量，也不做任何文件系统探测。
    /// 路径由调用方解析后传入。
    /// 引擎只负责：拿到一个路径 → 读 → 解析 → 返回对象。
    /// </para>
    ///
    /// <para>
    /// <b>2026-09 · 调参路径一并移出：</b>原 <c>TuningPath</c> 已删除。调参 JSON 从不由
    /// 引擎读取 —— <c>TuningParams</c> 虽有 119 个 public 字段，引擎实际消费 0 个。
    /// 调参属游戏内容，调用方在自己的 <c>IImpactResolver</c> 实现里自行加载，
    /// 本接口不再为此暴露路径。
    /// </para>
    /// </summary>
    public interface IGameDataPaths
    {
        /// <summary>世界种子 JSON 的绝对或相对路径。</summary>
        string SeedPath { get; }
    }

    /// <summary>
    /// 最简实现：路径显式给出。游戏层用它把解析结果注入引擎。
    /// </summary>
    public sealed class ExplicitGameDataPaths : IGameDataPaths
    {
        public string SeedPath { get; }

        public ExplicitGameDataPaths(string seedPath)
        {
            if (string.IsNullOrEmpty(seedPath))
                throw new ArgumentNullException(nameof(seedPath));

            SeedPath = seedPath;
        }
    }
}

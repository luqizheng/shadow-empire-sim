using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 游戏数据路径解析契约（2026-09-20 引擎/游戏解耦）。

    /// <para>
    /// <b>为什么需要这个接口：</b>解耦前，引擎常量 <c>SeedLoader.DefaultSeedPath</c>
    /// 与 <c>TuningParams.DefaultTuningPath</c> 硬编码了 <c>"sim/seed/world_v0.6.json"</c>
    /// 这类路径，服务器层甚至从 CWD 向上查找 repo root。这使引擎**知道游戏仓库长什么样**，
    /// 是本次解耦要消除的核心耦合。
    /// </para>
    ///
    /// <para>
    /// <b>解耦后的规则：</b>引擎不持有任何路径常量，也不做任何文件系统探测。
    /// 路径由游戏层（Nirvana.Core / Nirvana.Server / Nirvana.Cli）解析后传入。
    /// 引擎只负责：拿到一个路径 → 读 → 解析 → 返回对象。
    /// </para>
    ///
    /// <para>
    /// <b>判据（可 CI 检查）：</b>引擎的 <c>.cs / .csproj</c> 中不得出现
    /// <c>using</c> 任何 <c>Nirvana.*</c> 命名空间、不得 <c>ProjectReference</c>
    /// 任何游戏项目、不得硬编码 <c>data/</c> 路径或具体势力名。
    /// 注释中提及迁移来源不违反本判据（仅作为沿革留存）。
    /// </para>
    /// </summary>
    public interface IGameDataPaths
    {
        /// <summary>世界种子 JSON 的绝对或相对路径。</summary>
        string SeedPath { get; }

        /// <summary>调参 JSON 的绝对或相对路径。</summary>
        string TuningPath { get; }
    }

    /// <summary>
    /// 最简实现：两个路径都显式给出。游戏层用它把解析结果注入引擎。
    /// </summary>
    public sealed class ExplicitGameDataPaths : IGameDataPaths
    {
        public string SeedPath { get; }
        public string TuningPath { get; }

        public ExplicitGameDataPaths(string seedPath, string tuningPath)
        {
            if (string.IsNullOrEmpty(seedPath))
                throw new ArgumentNullException(nameof(seedPath));
            if (string.IsNullOrEmpty(tuningPath))
                throw new ArgumentNullException(nameof(tuningPath));

            SeedPath = seedPath;
            TuningPath = tuningPath;
        }
    }
}

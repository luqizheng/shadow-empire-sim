using System.IO;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 种子加载入口（ADR-0002 D1）。
    ///
    /// <para>
    /// <b>2026-09-20 解耦修订：</b>
    /// 本类此前持有 <c>DefaultSeedPath = "sim/seed/world_v0.6.json"</c> 常量，
    /// 并内含 <c>LoadThreeNationsHardcoded()</c> 兜底方法（写死 beiming / zhongzhou /
    /// nanzheng 三国及其全部数值）。这两者都是**游戏内容**，不属于引擎：
    /// </para>
    /// <list type="bullet">
    ///   <item>路径常量使引擎知道了游戏仓库的目录结构；</item>
    ///   <item>硬编码三国使引擎携带了《暗流涅槃》的具体设定。</item>
    /// </list>
    /// <para>
    /// 修订后：路径必须由调用方（游戏层）传入；兜底数据已迁至
    /// <c>Nirvana.Core</c> 的游戏数据侧。引擎只读路径、不猜路径、不持有游戏数值。
    /// </para>
    ///
    /// <para>
    /// <b>迁移映射：</b>
    /// <list type="bullet">
    ///   <item><c>DefaultSeedPath</c> → 删除。调用方传路径。</item>
    ///   <item><c>LoadThreeNations()</c>（无参 / 带 seed 的原重载）→ 删除，避免引擎隐含默认路径。</item>
    ///   <item><c>LoadThreeNationsHardcoded()</c> → 迁至 <c>Nirvana.Core.GameSeedLoader</c>。</item>
    /// </list>
    /// </para>
    /// </summary>
    public static class SeedLoader
    {
        /// <summary>
        /// 从显式路径加载世界状态（唯一入口）。
        ///
        /// <para>
        /// 缺文件即抛错，**不做任何兜底**——兜底会掩盖"游戏数据没就位"这一真实错误，
        /// 并让引擎偷偷携带游戏数值（解耦前正是如此）。
        /// </para>
        /// </summary>
        /// <param name="seedFilePath">种子 JSON 路径，由游戏层解析后传入。</param>
        /// <param name="seed">PRNG 世界种子（ADR-0001 D7）。</param>
        public static WorldState Load(int seed, string seedFilePath)
        {
            if (string.IsNullOrEmpty(seedFilePath))
                throw new System.ArgumentNullException(nameof(seedFilePath));

            if (!File.Exists(seedFilePath))
                throw new FileNotFoundException(
                    $"Seed JSON not found: {seedFilePath}");

            return JsonLoader.LoadSeed(seedFilePath, seed);
        }

        /// <summary>
        /// 从 <see cref="IGameDataPaths"/> 加载（游戏层注入路径的推荐用法）。
        /// </summary>
        public static WorldState Load(int seed, IGameDataPaths paths)
        {
            if (paths == null)
                throw new System.ArgumentNullException(nameof(paths));

            return Load(seed, paths.SeedPath);
        }
    }
}

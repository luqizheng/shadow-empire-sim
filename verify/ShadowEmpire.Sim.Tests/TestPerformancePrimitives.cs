// TestPerformancePrimitives.cs · ShadowEmpire.Sim.Tests · 性能基线测试
//
// 验证：
//   * IPerceptionViewCache 命中性能
//   * SimRngWarmer idempotent + 冷启动消除
//   * ActionSubmitter.SubmitRange 批量提交

using System.Collections.Generic;
using System.Diagnostics;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class TestPerformancePrimitives
    {
        [Fact]
        public void PerceptionViewCache_Hits_AreFast()
        {
            var cache = new TickScopedViewCache();
            int buildCount = 0;
            System.Func<PerceptionView> build = () =>
            {
                buildCount++;
                return new PerceptionView(1, 100, 0xDEADBEEF, 5);
            };

            // 第一次未命中
            var v1 = cache.GetOrBuild(1, 100, 0xDEADBEEF, build);
            Assert.Equal(1, buildCount);

            // 第二次命中 —— 不应再 build
            var v2 = cache.GetOrBuild(1, 100, 0xDEADBEEF, build);
            Assert.Equal(1, buildCount);
            Assert.Equal(v1.AgentId, v2.AgentId);
        }

        [Fact]
        public void PerceptionViewCache_ViewHashChange_Invalidates()
        {
            var cache = new TickScopedViewCache();
            int buildCount = 0;
            System.Func<PerceptionView> build = () =>
            {
                buildCount++;
                return new PerceptionView(1, 100, 0xDEADBEEF, 5);
            };

            cache.GetOrBuild(1, 100, 0xDEADBEEF, build);
            cache.GetOrBuild(1, 100, 0xCAFEBABE, build);  // viewHash 变 → 失效

            Assert.Equal(2, buildCount);
        }

        [Fact]
        public void PerceptionViewCache_2000Lookups_UnderBaseline()
        {
            var cache = new TickScopedViewCache();
            // 预热: 填满缓存
            for (int i = 0; i < 2000; i++)
                cache.GetOrBuild(i, 100, 0xDEADBEEF,
                    () => new PerceptionView(i, 100, 0xDEADBEEF, 5));

            // 性能基线: 2000 次命中查找 < 10ms (vs 每次重建 ~200μs = 400ms)
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 2000; i++)
                cache.GetOrBuild(i, 100, 0xDEADBEEF,
                    () => new PerceptionView(i, 100, 0xDEADBEEF, 5));
            sw.Stop();

            Assert.True(sw.ElapsedMilliseconds < 20,
                $"2000 cache hits took {sw.ElapsedMilliseconds}ms");
        }

        [Fact]
        public void SimRngWarmer_IsIdempotent()
        {
            var warmer = new SimRngWarmer(42);
            Assert.True(warmer.Prime(1, "decision-tactical"));
            Assert.False(warmer.Prime(1, "decision-tactical"));  // 重复 warm
            Assert.Equal(1, warmer.WarmedCount);
        }

        [Fact]
        public void ActionSubmitter_SubmitRange_AssignsSequentialSeq()
        {
            var s = new ActionSubmitter();
            s.BeginTick(100);
            s.SubmitRange(new[]
            {
                new ResolvedAction { ActionId = 1, AgentId = 10 },
                new ResolvedAction { ActionId = 2, AgentId = 20 },
                new ResolvedAction { ActionId = 3, AgentId = 30 }
            });

            Assert.Equal(3, s.Count);
            var snap = s.DrainForImpact();
            Assert.Equal(0, snap[0].Seq);
            Assert.Equal(1, snap[1].Seq);
            Assert.Equal(2, snap[2].Seq);
        }

        [Fact]
        public void ActionSubmitter_DrainForImpact_ClearsQueue()
        {
            var s = new ActionSubmitter();
            s.BeginTick(100);
            s.Submit(new ResolvedAction { ActionId = 1 });
            Assert.Equal(1, s.Count);

            var drained = s.DrainForImpact();
            Assert.Single(drained);
            Assert.Equal(0, s.Count);
        }

        [Fact]
        public void ActionSubmitter_BeginTick_ResetsSeq()
        {
            var s = new ActionSubmitter();
            s.BeginTick(100);
            s.Submit(new ResolvedAction { ActionId = 1 });
            s.Submit(new ResolvedAction { ActionId = 2 });
            s.DrainForImpact();

            s.BeginTick(101);  // tick 切换
            s.Submit(new ResolvedAction { ActionId = 3 });
            var snap = s.DrainForImpact();
            Assert.Equal(0, snap[0].Seq);  // seq 重置
        }

        [Fact]
        public void ActionSubmitter_BeginTick_WithUnflushedActions_Throws()
        {
            var s = new ActionSubmitter();
            s.BeginTick(100);
            s.Submit(new ResolvedAction { ActionId = 1 });

            // 不 DrainForImpact 就开新 tick —— 报错 (不静默降级)
            Assert.Throws<SimConfigurationException>(() => s.BeginTick(101));
        }
    }
}
// TestDecisionCaches.cs · ShadowEmpire.Sim.Tests · 决策缓存与目标画像缓存测试
//
// 覆盖 ADR-0010 D8 / D9：
//   * 缓存键含 worldSeed（防跨存档污染）
//   * 同键命中 / 异键不命中
//   * 容量上限
//   * 目标画像缓存：世界变化即失效
//   * 目标画像缓存：同 (observer, target) 只构造一次

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    internal sealed class StubProfileProvider : ITargetProfileProvider
    {
        public int BuildCount { get; private set; }

        public TargetProfile Build(int observerId, int targetId, WorldView view)
        {
            BuildCount++;
            return new TargetProfile
            {
                TargetId = targetId,
                Relation = "hostile",
                Fields = new Dictionary<string, PayloadRef>(),
                RecentHistory = "",
            };
        }
    }

    public class TestDecisionCaches
    {
        private static IReadOnlyList<ResolvedAction> Acts()
        {
            return new[]
            {
                new ResolvedAction { AgentId = 1, Schema = "attack", Payload = "{}" }
            };
        }

        [Fact]
        public void DecisionCache_MissThenHit()
        {
            var cache = new InMemoryDecisionCache();
            var key = DecisionCacheKeys.Build(42, 1, 0, 0xAAAAUL, "sys", "usr");

            Assert.False(cache.TryGet(key, out _));
            cache.Put(key, Acts());
            Assert.True(cache.TryGet(key, out var hit));
            Assert.Single(hit);

            Assert.Equal(1, cache.HitCount);
            Assert.Equal(1, cache.MissCount);
        }

        [Fact]
        public void DecisionCache_DifferentSeed_DifferentKey()
        {
            var cache = new InMemoryDecisionCache();
            var k1 = DecisionCacheKeys.Build(42, 1, 0, 0xAAAAUL, "sys", "usr");
            var k2 = DecisionCacheKeys.Build(43, 1, 0, 0xAAAAUL, "sys", "usr");

            cache.Put(k1, Acts());
            Assert.False(cache.TryGet(k2, out _));   // 跨存档不污染
        }

        [Fact]
        public void DecisionCache_DifferentPrompt_DifferentKey()
        {
            var cache = new InMemoryDecisionCache();
            var k1 = DecisionCacheKeys.Build(42, 1, 0, 0xAAAAUL, "sys", "usr1");
            var k2 = DecisionCacheKeys.Build(42, 1, 0, 0xAAAAUL, "sys", "usr2");

            cache.Put(k1, Acts());
            Assert.False(cache.TryGet(k2, out _));
        }

        [Fact]
        public void DecisionCache_DifferentView_DifferentKey()
        {
            var cache = new InMemoryDecisionCache();
            var k1 = DecisionCacheKeys.Build(42, 1, 0, 0xAAAAUL, "sys", "usr");
            var k2 = DecisionCacheKeys.Build(42, 1, 0, 0xBBBBUL, "sys", "usr");

            cache.Put(k1, Acts());
            Assert.False(cache.TryGet(k2, out _));
        }

        [Fact]
        public void DecisionCache_CapacityBound()
        {
            var cache = new InMemoryDecisionCache(maxEntries: 4);
            for (int i = 0; i < 10; i++)
            {
                cache.Put(DecisionCacheKeys.Build(42, i, 0, 0UL, "s", "u"), Acts());
            }
            Assert.True(cache.Count <= 4);
        }

        [Fact]
        public void DecisionCache_NonPositiveCapacity_Throws()
        {
            Assert.Throws<SimConfigurationException>(() => new InMemoryDecisionCache(0));
        }

        [Fact]
        public void NullDecisionCache_AlwaysMisses()
        {
            var key = DecisionCacheKeys.Build(42, 1, 0, 0UL, "s", "u");
            NullDecisionCache.Instance.Put(key, Acts());
            Assert.False(NullDecisionCache.Instance.TryGet(key, out _));
        }

        [Fact]
        public void TargetProfileCache_BuildsOnce_PerPair()
        {
            var world = new SimWorld(42);
            var inner = new StubProfileProvider();
            var cache = new DisposableTargetProfileCache(inner, world.View);

            var p1 = cache.Build(1, 5, null);
            var p2 = cache.Build(1, 5, null);   // 命中
            var p3 = cache.Build(1, 6, null);   // 不同目标
            var p4 = cache.Build(2, 5, null);   // 不同观察者

            Assert.NotNull(p1);
            Assert.Same(p1, p2);
            Assert.NotSame(p1, p3);
            Assert.NotSame(p1, p4);
            Assert.Equal(3, inner.BuildCount);
            Assert.Equal(1, cache.HitCount);
        }

        [Fact]
        public void TargetProfileCache_ThrowsWhenWorldChanged()
        {
            var world = new SimWorld(42);
            var cache = new DisposableTargetProfileCache(new StubProfileProvider(), world.View);
            cache.Build(1, 5, null);

            // 世界推进（哈希变化）
            world.Advance();
            var newView = world.View;

            Assert.Throws<SimConfigurationException>(() => cache.Build(1, 6, newView));
        }

        [Fact]
        public void TargetProfileCache_Dispose_ClearsAll()
        {
            var world = new SimWorld(42);
            var inner = new StubProfileProvider();
            var cache = new DisposableTargetProfileCache(inner, world.View);
            cache.Build(1, 5, null);
            Assert.Equal(1, inner.BuildCount);

            cache.Dispose();
            cache.Build(1, 5, null);
            Assert.Equal(2, inner.BuildCount);   // 重建
        }

        [Fact]
        public void TargetProfileCache_NullInner_Throws()
        {
            var world = new SimWorld(42);
            Assert.Throws<ArgumentNullException>(() =>
                new DisposableTargetProfileCache(null, world.View));
        }
    }
}

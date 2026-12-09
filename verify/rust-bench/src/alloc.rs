//! 分配计数全局分配器 —— 本基准唯一的 `unsafe`,且只包一层 `std::alloc::System`。
//!
//! 为什么需要它:任务要求记录内存占用与分配量,而 Rust 标准库没有
//! .NET `GC.GetTotalAllocatedBytes` / `GC.GetTotalMemory` 的对应物;
//! 引入第三方 crate(如 jemalloc / dhat)违反硬约束。包装 `System` 是
//! 零依赖下唯一的测量通道。
//!
//! 口径(写读数时必须带上):
//!   * `total()` = 进程累计「请求分配」字节数(realloc 按新尺寸计,
//!     无论是否原地扩展 —— 是近似值,不是 .NET 语义的逐位复刻);
//!   * `live()`  = 当前存活字节数(alloc − dealloc);
//!   * `peak()`  = 自上次 `reset_peak()` 以来的 live 峰值。
//!
//! 计数器覆盖整个进程(含基准自身开销),各场景一致 —— 场景间可比,
//! 与引擎生产读数之间留有统一的小偏置(每次 alloc 2~3 次原子 RMW)。

use std::alloc::{GlobalAlloc, Layout, System};
use std::sync::atomic::{AtomicUsize, Ordering};

static TOTAL: AtomicUsize = AtomicUsize::new(0);
static LIVE: AtomicUsize = AtomicUsize::new(0);
static PEAK: AtomicUsize = AtomicUsize::new(0);

pub struct CountingAlloc;

impl CountingAlloc {
    fn track_alloc(&self, size: usize) {
        TOTAL.fetch_add(size, Ordering::Relaxed);
        let live = LIVE.fetch_add(size, Ordering::Relaxed) + size;
        loop {
            let peak = PEAK.load(Ordering::Relaxed);
            if live <= peak || PEAK.compare_exchange_weak(peak, live, Ordering::Relaxed, Ordering::Relaxed).is_ok() {
                break;
            }
        }
    }
}

unsafe impl GlobalAlloc for CountingAlloc {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        let p = System.alloc(layout);
        if !p.is_null() {
            self.track_alloc(layout.size());
        }
        p
    }

    unsafe fn alloc_zeroed(&self, layout: Layout) -> *mut u8 {
        let p = System.alloc_zeroed(layout);
        if !p.is_null() {
            self.track_alloc(layout.size());
        }
        p
    }

    unsafe fn dealloc(&self, p: *mut u8, layout: Layout) {
        System.dealloc(p, layout);
        LIVE.fetch_sub(layout.size(), Ordering::Relaxed);
    }

    unsafe fn realloc(&self, p: *mut u8, old: Layout, new_size: usize) -> *mut u8 {
        let q = System.realloc(p, old, new_size);
        if !q.is_null() {
            TOTAL.fetch_add(new_size, Ordering::Relaxed);
            let delta = new_size as isize - old.size() as isize;
            let live = LIVE.fetch_add(delta.max(0) as usize, Ordering::Relaxed);
            if delta < 0 {
                LIVE.fetch_sub((-delta) as usize, Ordering::Relaxed);
            } else {
                let live = live + delta as usize;
                loop {
                    let peak = PEAK.load(Ordering::Relaxed);
                    if live <= peak || PEAK.compare_exchange_weak(peak, live, Ordering::Relaxed, Ordering::Relaxed).is_ok() {
                        break;
                    }
                }
            }
        }
        q
    }
}

/// 进程累计请求分配的字节数。
#[must_use]
pub fn total() -> usize {
    TOTAL.load(Ordering::Relaxed)
}

/// 当前存活字节数。
#[must_use]
pub fn live() -> usize {
    LIVE.load(Ordering::Relaxed)
}

/// 自上次 `reset_peak` 以来的 live 峰值。
#[must_use]
pub fn peak() -> usize {
    PEAK.load(Ordering::Relaxed)
}

/// 以当前 live 重置峰值基线(每次测量开始时调用)。
pub fn reset_peak() {
    PEAK.store(LIVE.load(Ordering::Relaxed), Ordering::Relaxed);
}

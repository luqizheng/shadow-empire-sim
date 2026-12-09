//! 统计工具 —— 分布分位、最小二乘拟合、逐段指数、分桶。
//!
//! 全部手写(零第三方依赖)。输入单位统一为 f64 毫秒。

/// 均值。
#[must_use]
pub fn mean(xs: &[f64]) -> f64 {
    if xs.is_empty() {
        return 0.0;
    }
    xs.iter().sum::<f64>() / xs.len() as f64
}

/// 分位数(`q ∈ (0,1]`)。最近秩法:排序后取第 `ceil(q*n)-1` 个。
#[must_use]
pub fn percentile(sorted: &[f64], q: f64) -> f64 {
    if sorted.is_empty() {
        return 0.0;
    }
    let n = sorted.len();
    let rank = ((q * n as f64).ceil() as usize).clamp(1, n);
    sorted[rank - 1]
}

/// 最小二乘拟合 `y = a + b·x`,返回 `(a, b)`。
#[must_use]
pub fn linfit(xs: &[f64], ys: &[f64]) -> (f64, f64) {
    let n = xs.len() as f64;
    let (sx, sy) = (xs.iter().sum::<f64>(), ys.iter().sum::<f64>());
    let sxx = xs.iter().map(|x| x * x).sum::<f64>();
    let sxy = xs.iter().zip(ys).map(|(x, y)| x * y).sum::<f64>();
    let det = n * sxx - sx * sx;
    if det.abs() < f64::EPSILON {
        return (0.0, 0.0);
    }
    let a = (sy * sxx - sx * sxy) / det;
    let b = (n * sxy - sx * sy) / det;
    (a, b)
}

/// 逐段经验指数 `p`:按 `y ∝ x^p` 对相邻两点求 `ln(y2/y1)/ln(x2/x1)`。
#[must_use]
pub fn segment_exponents(xs: &[f64], ys: &[f64]) -> Vec<(f64, f64, f64)> {
    let mut out = Vec::new();
    for w in xs.windows(2).zip(ys.windows(2)) {
        let (xx, yy) = w;
        let (x0, x1) = (xx[0], xx[1]);
        let (y0, y1) = (yy[0], yy[1]);
        if x0 > 0.0 && x1 > 0.0 && y0 > 0.0 && y1 > 0.0 {
            let p = (y1.ln() - y0.ln()) / (x1.ln() - x0.ln());
            out.push((x0, x1, p));
        }
    }
    out
}

/// 逐 tick 序列按固定桶宽聚合:`(均值, p50, p95, 最大, 桶内样本数)`。
#[must_use]
pub fn buckets(values: &[f64], width: usize) -> Vec<(f64, f64, f64, f64, usize)> {
    values
        .chunks(width)
        .map(|c| {
            let mut s = c.to_vec();
            s.sort_by(|a, b| a.partial_cmp(b).expect("无 NaN"));
            (
                mean(c),
                percentile(&s, 0.50),
                percentile(&s, 0.95),
                s[s.len() - 1],
                c.len(),
            )
        })
        .collect()
}

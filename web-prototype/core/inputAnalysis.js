/**
 * 滑鼠原始輸入品質分析（純函式，供輸入診斷工具與未來測試模組共用）
 *
 * 輸入事件格式：{ t: 毫秒時間戳 (performance.now / event.timeStamp), dx, dy }
 */

/** 排序後取百分位數（線性內插）。 */
export function percentile(sortedValues, p) {
  if (sortedValues.length === 0) return NaN;
  const idx = (sortedValues.length - 1) * p;
  const lo = Math.floor(idx), hi = Math.ceil(idx);
  return sortedValues[lo] + (sortedValues[hi] - sortedValues[lo]) * (idx - lo);
}

/**
 * 事件時間間隔統計，估計「實際收到」的輸入回報率。
 * 只計算有移動的事件；間隔 > gapMs 的視為使用者停頓，排除。
 */
export function eventRateStats(events, gapMs = 50) {
  const moving = events.filter((e) => e.dx !== 0 || e.dy !== 0);
  const intervals = [];
  for (let i = 1; i < moving.length; i++) {
    const d = moving[i].t - moving[i - 1].t;
    if (d > 0 && d <= gapMs) intervals.push(d);
  }
  intervals.sort((a, b) => a - b);
  const median = percentile(intervals, 0.5);
  return {
    eventCount: moving.length,
    intervalCount: intervals.length,
    medianIntervalMs: median,
    p10IntervalMs: percentile(intervals, 0.1),
    p90IntervalMs: percentile(intervals, 0.9),
    estimatedHz: intervals.length ? 1000 / median : NaN,
    // 時間戳解析度不足（同一毫秒內多筆）的比例
    zeroIntervalRatio: moving.length > 1
      ? moving.slice(1).filter((e, i) => e.t === moving[i].t).length / (moving.length - 1)
      : 0,
  };
}

/**
 * 檢查 delta 是否皆為整數。
 * Raw counts 應為整數；出現小數表示瀏覽器做了縮放（如 Windows 顯示縮放 / 加速），
 * 此時 delta 不等於硬體 count，不可直接當作 VALORANT 輸入。
 */
export function integrality(events) {
  let total = 0, fractional = 0;
  for (const e of events) {
    for (const v of [e.dx, e.dy]) {
      if (v === 0) continue;
      total++;
      if (Math.abs(v - Math.round(v)) > 1e-6) fractional++;
    }
  }
  return { nonZeroValues: total, fractionalValues: fractional, allIntegers: fractional === 0 };
}

/** 加總位移。 */
export function sumDeltas(events) {
  let x = 0, y = 0, pathLen = 0;
  for (const e of events) {
    x += e.dx;
    y += e.dy;
    pathLen += Math.hypot(e.dx, e.dy);
  }
  return { x, y, pathLength: pathLen };
}

/**
 * DPI 校準：使用者沿尺移動已知實體距離 distanceCm，量得 counts。
 * 多次試驗取平均並計算變異係數與與宣稱 DPI 的偏差。
 */
export function estimateDpi(trials, declaredDpi) {
  const est = trials
    .filter((t) => t.distanceCm > 0 && Math.abs(t.counts) > 0)
    .map((t) => (Math.abs(t.counts) / t.distanceCm) * 2.54);
  if (est.length === 0) return null;
  const mean = est.reduce((a, b) => a + b, 0) / est.length;
  const sd = est.length > 1
    ? Math.sqrt(est.reduce((a, b) => a + (b - mean) ** 2, 0) / (est.length - 1))
    : 0;
  const cv = sd / mean;
  const deviation = declaredDpi ? (mean - declaredDpi) / declaredDpi : null;
  // 可信度：試驗次數足夠且變異小
  let confidence = 'low';
  if (est.length >= 3 && cv < 0.03) confidence = 'high';
  else if (est.length >= 2 && cv < 0.06) confidence = 'medium';
  return { estimates: est, meanDpi: mean, sdDpi: sd, cv, deviationFromDeclared: deviation, confidence };
}

/**
 * 方向反轉次數（用於修正次數 / 震盪偵測的基礎）。
 * 只計算單軸上符號改變，且忽略 |delta| < minCounts 的雜訊。
 */
export function directionChanges(events, axis = 'dx', minCounts = 1) {
  let last = 0, changes = 0;
  for (const e of events) {
    const v = e[axis];
    if (Math.abs(v) < minCounts) continue;
    const s = Math.sign(v);
    if (last !== 0 && s !== last) changes++;
    last = s;
  }
  return changes;
}

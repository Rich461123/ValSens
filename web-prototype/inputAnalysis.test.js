import { describe, it, assertClose, assertEqual, assertTrue } from './runner.js';
import * as A from './core/inputAnalysis.js';

describe('百分位數', () => {
  it('中位數（奇數）', () => assertEqual(A.percentile([1, 2, 3], 0.5), 2));
  it('線性內插', () => assertClose(A.percentile([0, 10], 0.25), 2.5, 1e-12));
});

describe('事件回報率', () => {
  // 模擬 1000 Hz：每 1 ms 一筆
  const ev = Array.from({ length: 200 }, (_, i) => ({ t: i, dx: 1, dy: 0 }));
  it('1 ms 間隔 → 1000 Hz', () => assertClose(A.eventRateStats(ev).estimatedHz, 1000, 1e-9));
  it('排除停頓間隔', () => {
    const withGap = [...ev, { t: 1000, dx: 1, dy: 0 }];
    assertClose(A.eventRateStats(withGap).estimatedHz, 1000, 1e-9);
  });
  it('忽略零移動事件', () => {
    const mixed = [{ t: 0, dx: 1, dy: 0 }, { t: 1, dx: 0, dy: 0 }, { t: 2, dx: 1, dy: 0 }];
    assertEqual(A.eventRateStats(mixed).eventCount, 2);
  });
});

describe('整數性檢查', () => {
  it('raw counts 皆為整數', () => assertTrue(A.integrality([{ dx: 3, dy: -1 }, { dx: 0, dy: 2 }]).allIntegers));
  it('偵測縮放後的小數', () => {
    const r = A.integrality([{ dx: 1.25, dy: 0 }, { dx: 2, dy: 0 }]);
    assertEqual(r.fractionalValues, 1);
    assertTrue(!r.allIntegers);
  });
});

describe('DPI 校準估計', () => {
  it('10 cm 移動 3150 counts → ≈ 800 DPI', () => {
    const r = A.estimateDpi([{ distanceCm: 10, counts: 3150 }], 800);
    assertClose(r.meanDpi, 800.1, 1e-9);
    assertClose(r.deviationFromDeclared, 0.1 / 800, 1e-12);
  });
  it('三次一致的試驗 → 高可信度', () => {
    const r = A.estimateDpi([
      { distanceCm: 10, counts: 3150 }, { distanceCm: 10, counts: -3140 }, { distanceCm: 10, counts: 3160 },
    ], 800);
    assertEqual(r.confidence, 'high');
  });
  it('變異大 → 低可信度', () => {
    const r = A.estimateDpi([{ distanceCm: 10, counts: 3000 }, { distanceCm: 10, counts: 4000 }], 800);
    assertEqual(r.confidence, 'low');
  });
  it('無有效資料回傳 null', () => assertEqual(A.estimateDpi([], 800), null));
});

describe('方向反轉', () => {
  it('左右來回 3 次反轉', () => {
    const ev = [5, 3, -2, -4, 1, 2, -1].map((dx) => ({ dx, dy: 0 }));
    assertEqual(A.directionChanges(ev), 3);
  });
  it('忽略小於門檻的雜訊', () => {
    const ev = [5, -1, 5].map((dx) => ({ dx, dy: 0 }));
    assertEqual(A.directionChanges(ev, 'dx', 2), 0);
  });
});

describe('位移加總', () => {
  it('淨位移與路徑長', () => {
    const s = A.sumDeltas([{ dx: 3, dy: 4 }, { dx: -3, dy: -4 }]);
    assertEqual(s.x, 0); assertEqual(s.y, 0); assertClose(s.pathLength, 10, 1e-12);
  });
});

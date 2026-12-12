import { describe, it, assertClose, assertEqual, assertTrue, assertThrows } from './runner.js';
import * as S from './core/sensitivity.js';

describe('eDPI', () => {
  it('800 × 0.35 = 280', () => assertClose(S.edpi(800, 0.35), 280, 1e-9));
  it('400 × 0.70 = 1600 × 0.175 = 280', () => {
    assertClose(S.edpi(400, 0.7), 280, 1e-9);
    assertClose(S.edpi(1600, 0.175), 280, 1e-9);
  });
  it('拒絕 0 / 負數 / NaN', () => {
    assertThrows(() => S.edpi(0, 0.4));
    assertThrows(() => S.edpi(800, -1));
    assertThrows(() => S.edpi(NaN, 0.4));
  });
});

describe('cm/360°', () => {
  // 獨立計算：360 × 2.54 / (800 × 0.4 × 0.07) = 914.4 / 22.4
  it('800 DPI × 0.4 = 40.821 cm（與公開換算器 40.8 cm 一致）', () =>
    assertClose(S.cmPer360(800, 0.4), 914.4 / 22.4, 1e-9));
  it('800 DPI × 0.35 ≈ 46.653 cm', () => assertClose(S.cmPer360(800, 0.35), 46.653, 1e-3));
  it('相同 eDPI → 相同 cm/360', () =>
    assertClose(S.cmPer360(400, 0.7), S.cmPer360(1600, 0.175), 1e-9));
  it('與 sensForCmPer360 互為反函數', () =>
    assertClose(S.sensForCmPer360(800, S.cmPer360(800, 0.327)), 0.327, 1e-12));
  it('inch/360 = cm/360 ÷ 2.54', () =>
    assertClose(S.inchPer360(800, 0.4), S.cmPer360(800, 0.4) / 2.54, 1e-12));
});

describe('轉向角度', () => {
  it('1 count @ sens 1 = 0.07°', () => assertClose(S.countsToDegrees(1, 1), 0.07, 1e-12));
  it('100 counts @ 0.35 = 2.45°', () => assertClose(S.countsToDegrees(100, 0.35), 2.45, 1e-12));
  it('負向 counts 產生負角度', () => assertClose(S.countsToDegrees(-10, 0.5), -0.35, 1e-12));
  it('degreesToCounts 為反函數', () => assertClose(S.degreesToCounts(S.countsToDegrees(1234, 0.41), 0.41), 1234, 1e-9));
  it('360° 所需 cm 等於 cmPer360', () =>
    assertClose(S.degreesToCm(360, 800, 0.35), S.cmPer360(800, 0.35), 1e-9));
  it('cmToDegrees(cmPer360) = 360°', () =>
    assertClose(S.cmToDegrees(S.cmPer360(1600, 0.2), 1600, 0.2), 360, 1e-9));
  it('垂直係數目前與水平相同', () => assertClose(S.degPerCount(0.5, 'y'), S.degPerCount(0.5, 'x'), 1e-15));
});

describe('距離換算', () => {
  it('800 counts @ 800 DPI = 2.54 cm', () => assertClose(S.countsToCm(800, 800), 2.54, 1e-12));
  it('cmToCounts 為反函數', () => assertClose(S.cmToCounts(S.countsToCm(555, 1600), 1600), 555, 1e-9));
});

describe('等 eDPI 換 DPI（模式 B）', () => {
  it('sensForEdpi(1600, 280) = 0.175', () => assertClose(S.sensForEdpi(1600, 280), 0.175, 1e-12));
  it('speedRatio 跨 DPI 比較', () => {
    assertClose(S.speedRatio({ dpi: 800, sens: 0.35 }, { dpi: 1600, sens: 0.175 }), 1, 1e-12);
    assertClose(S.speedRatio({ dpi: 800, sens: 0.3 }, { dpi: 800, sens: 0.36 }), 1.2, 1e-12);
  });
  it('相同 eDPI 下，高 DPI 角度步進較細', () => {
    const lo = S.degPerCount(S.sensForEdpi(400, 280));
    const hi = S.degPerCount(S.sensForEdpi(1600, 280));
    assertClose(lo, 0.049, 1e-12);
    assertClose(hi, 0.01225, 1e-12);
    assertClose(lo / hi, 4, 1e-9);
  });
});

describe('角度量化', () => {
  it('0.2° @ 400 DPI × 0.7 量化誤差', () => {
    const q = S.quantization(0.2, 0.7);
    assertClose(q.stepDeg, 0.049, 1e-12);
    assertEqual(q.counts, 4);
    assertClose(q.reachableDeg, 0.196, 1e-12);
    assertClose(q.quantizationErrorDeg, -0.004, 1e-12);
  });
  it('量化誤差不超過半個步進', () => {
    for (const deg of [0.13, 0.5, 1.07, 2.333, 45.01]) {
      const q = S.quantization(deg, 0.35);
      assertTrue(Math.abs(q.quantizationErrorDeg) <= q.stepDeg / 2 + 1e-12, `deg=${deg}`);
    }
  });
});

describe('Baseline Profile', () => {
  const p = S.deriveProfile({ dpi: 800, sens: 0.35, scopedMultiplier: 1, pollingRate: 1000 });
  it('推導數值正確', () => {
    assertClose(p.edpi, 280, 1e-9);
    assertClose(p.cmPer360, S.cmPer360(800, 0.35), 1e-12);
    assertClose(p.degPerCountX, 0.0245, 1e-12);
    assertClose(p.cmPerDegree, p.cmPer360 / 360, 1e-12);
    assertClose(p.countsPerCm, 800 / 2.54, 1e-9);
  });
  it('物件被凍結（不可覆蓋原始設定）', () => {
    assertTrue(Object.isFrozen(p));
    try { p.sens = 9; } catch { /* strict mode 下會拋出 */ }
    assertEqual(p.sens, 0.35);
  });
  it('超出範圍的 sens 產生警告', () => {
    assertTrue(S.deriveProfile({ dpi: 800, sens: 12 }).warnings.length > 0);
    assertEqual(S.deriveProfile({ dpi: 800, sens: 0.4 }).warnings.length, 0);
  });
  it('sensitivityTable 比例', () => {
    const t = S.sensitivityTable(800, [0.3, 0.35, 0.42], { dpi: 800, sens: 0.35 });
    assertClose(t[1].ratioToBase, 1, 1e-12);
    assertClose(t[2].ratioToBase, 1.2, 1e-12);
    assertClose(t[0].cmPer180, t[0].cmPer360 / 2, 1e-12);
  });
});

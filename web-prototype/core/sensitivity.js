/**
 * VALORANT 滑鼠轉向數學模型（獨立封裝，方便未來驗證或修正）
 *
 * 模型假設（見 docs/phase1-research.md §1）：
 *   - 每個 mouse count 的轉向角度 = sensitivity × YAW_DEG_PER_COUNT
 *   - YAW_DEG_PER_COUNT = 0.07°（社群量測值，與 CS 0.022° × 3.1818… 換算一致；非 Riot 官方文件）
 *   - 垂直（pitch）係數假設與水平相同
 *   - 遊戲內無滑鼠加速、無平滑（VALORANT 使用 raw input）
 *
 * 所有角度單位為「度」，距離單位為 cm，除非函式名稱另有標示。
 * 本模組為純函式，無任何 DOM / 瀏覽器依賴。
 */

/** 每個 count、sensitivity = 1 時的水平轉向角度（度）。 */
export const YAW_DEG_PER_COUNT = 0.07;
/** 每個 count、sensitivity = 1 時的垂直轉向角度（度）。假設與 yaw 相同，待驗證。 */
export const PITCH_DEG_PER_COUNT = 0.07;
export const CM_PER_INCH = 2.54;

/** VALORANT 遊戲內設定允許的靈敏度範圍（用於輸入警告，不做硬性限制）。 */
export const SENS_SOFT_MIN = 0.01;
export const SENS_SOFT_MAX = 10;

function assertPositive(name, v) {
  if (typeof v !== 'number' || !Number.isFinite(v) || v <= 0) {
    throw new RangeError(`${name} 必須為正的有限數值，收到：${v}`);
  }
}
function assertFinite(name, v) {
  if (typeof v !== 'number' || !Number.isFinite(v)) {
    throw new RangeError(`${name} 必須為有限數值，收到：${v}`);
  }
}

/** eDPI = DPI × Sensitivity */
export function edpi(dpi, sens) {
  assertPositive('dpi', dpi);
  assertPositive('sens', sens);
  return dpi * sens;
}

/** 單一 count 的轉向角度（度），即遊戲內的最小角度步進（角度量化）。 */
export function degPerCount(sens, axis = 'x') {
  assertPositive('sens', sens);
  return sens * (axis === 'y' ? PITCH_DEG_PER_COUNT : YAW_DEG_PER_COUNT);
}

/** Angle = Mouse Counts × Sensitivity × 0.07° */
export function countsToDegrees(counts, sens, axis = 'x') {
  assertFinite('counts', counts);
  return counts * degPerCount(sens, axis);
}

/** 達到指定角度所需的 counts（可能為小數；實際輸入只能是整數 count）。 */
export function degreesToCounts(deg, sens, axis = 'x') {
  assertFinite('deg', deg);
  return deg / degPerCount(sens, axis);
}

/** counts → 實體移動距離（cm）。 */
export function countsToCm(counts, dpi) {
  assertFinite('counts', counts);
  assertPositive('dpi', dpi);
  return (counts / dpi) * CM_PER_INCH;
}

/** 實體移動距離（cm）→ counts。 */
export function cmToCounts(cm, dpi) {
  assertFinite('cm', cm);
  assertPositive('dpi', dpi);
  return (cm / CM_PER_INCH) * dpi;
}

/** 實體移動距離（cm）→ 轉向角度（度）。 */
export function cmToDegrees(cm, dpi, sens, axis = 'x') {
  return countsToDegrees(cmToCounts(cm, dpi), sens, axis);
}

/** 轉向角度（度）→ 所需實體移動距離（cm）。 */
export function degreesToCm(deg, dpi, sens, axis = 'x') {
  return countsToCm(degreesToCounts(deg, sens, axis), dpi);
}

/** cm/360° = 360 × 2.54 / (DPI × Sensitivity × 0.07) */
export function cmPer360(dpi, sens) {
  assertPositive('dpi', dpi);
  assertPositive('sens', sens);
  return (360 * CM_PER_INCH) / (dpi * sens * YAW_DEG_PER_COUNT);
}

/** inch/360° */
export function inchPer360(dpi, sens) {
  return cmPer360(dpi, sens) / CM_PER_INCH;
}

/** 已知 DPI 與目標 cm/360°，反推 Sensitivity。 */
export function sensForCmPer360(dpi, cm360) {
  assertPositive('dpi', dpi);
  assertPositive('cm360', cm360);
  return (360 * CM_PER_INCH) / (dpi * cm360 * YAW_DEG_PER_COUNT);
}

/** 已知 DPI 與目標 eDPI，反推 Sensitivity（模式 B：等 eDPI 換 DPI）。 */
export function sensForEdpi(dpi, targetEdpi) {
  assertPositive('dpi', dpi);
  assertPositive('targetEdpi', targetEdpi);
  return targetEdpi / dpi;
}

/**
 * 兩組設定之間的轉向比例（B 相對 A）。> 1 表示 B 較「快」（同距離轉更多角度）。
 * 比較的是 eDPI，因此可跨 DPI 比較。
 */
export function speedRatio(a, b) {
  return edpi(b.dpi, b.sens) / edpi(a.dpi, a.sens);
}

/**
 * 角度量化分析：在指定設定下，目標角度與「最接近的可達角度」之差。
 * 用於模式 B 分析不同 DPI 在相同 eDPI 下的微調解析度。
 */
export function quantization(deg, sens, axis = 'x') {
  const step = degPerCount(sens, axis);
  const exactCounts = deg / step;
  const counts = Math.round(exactCounts);
  const reachable = counts * step;
  return {
    stepDeg: step,
    exactCounts,
    counts,
    reachableDeg: reachable,
    quantizationErrorDeg: reachable - deg,
  };
}

/**
 * 建立 Baseline Profile 所需的全部推導數值。
 * 回傳的物件應被凍結並永久保存，不得被後續測試覆蓋。
 */
export function deriveProfile({ dpi, sens, scopedMultiplier = 1, pollingRate }) {
  assertPositive('dpi', dpi);
  assertPositive('sens', sens);
  assertPositive('scopedMultiplier', scopedMultiplier);
  if (pollingRate !== undefined) assertPositive('pollingRate', pollingRate);
  const warnings = [];
  if (sens < SENS_SOFT_MIN || sens > SENS_SOFT_MAX) {
    warnings.push(`Sensitivity ${sens} 超出 VALORANT 常見範圍 ${SENS_SOFT_MIN}–${SENS_SOFT_MAX}`);
  }
  if (dpi < 50 || dpi > 32000) warnings.push(`DPI ${dpi} 不太常見，請確認輸入正確`);
  return Object.freeze({
    dpi,
    sens,
    scopedMultiplier,
    pollingRate,
    edpi: edpi(dpi, sens),
    cmPer360: cmPer360(dpi, sens),
    inchPer360: inchPer360(dpi, sens),
    degPerCountX: degPerCount(sens, 'x'),
    degPerCountY: degPerCount(sens, 'y'),
    cmPerDegree: degreesToCm(1, dpi, sens),
    countsPerCm: cmToCounts(1, dpi),
    warnings: Object.freeze(warnings),
  });
}

/** 產生不同 Sensitivity 下的理論轉向距離表（UI「不同 Sensitivity 比較」使用）。 */
export function sensitivityTable(dpi, sensList, base) {
  const baseEdpi = base ? edpi(base.dpi, base.sens) : null;
  return sensList.map((s) => ({
    sens: s,
    edpi: edpi(dpi, s),
    cmPer360: cmPer360(dpi, s),
    cmPer90: degreesToCm(90, dpi, s),
    cmPer180: degreesToCm(180, dpi, s),
    degPerCount: degPerCount(s),
    ratioToBase: baseEdpi ? edpi(dpi, s) / baseEdpi : null,
  }));
}

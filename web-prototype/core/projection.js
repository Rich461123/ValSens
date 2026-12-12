/**
 * 角度 ↔ 畫面座標換算（直線透視投影 / rectilinear projection）
 *
 * 本工具自行渲染測試場景，相機參數由本模組定義：
 *   - 參考水平 FOV：103°（VALORANT 在 16:9 下的固定水平 FOV）
 *   - 垂直 FOV 由 16:9 參考比例推得 ≈ 70.53°
 *
 * 注意：測試的「角度誤差」是以相機轉向角度（yaw / pitch）計算，
 * 不是以像素計算，因此結果與螢幕解析度無關；像素換算只用於繪製。
 */

const DEG = Math.PI / 180;

export const VALORANT_HFOV_16_9 = 103;

/** 由水平 FOV 與長寬比推得垂直 FOV（度）。 */
export function verticalFov(hfovDeg, aspect) {
  return (2 * Math.atan(Math.tan((hfovDeg * DEG) / 2) / aspect)) / DEG;
}

/** 由垂直 FOV 與長寬比推得水平 FOV（度）。 */
export function horizontalFov(vfovDeg, aspect) {
  return (2 * Math.atan(Math.tan((vfovDeg * DEG) / 2) * aspect)) / DEG;
}

/** 參考垂直 FOV（16:9 下 103° 水平）。 */
export const VALORANT_VFOV = verticalFov(VALORANT_HFOV_16_9, 16 / 9);

/** 焦距（像素）：螢幕中心到投影平面的距離。 */
export function focalLengthPx(widthPx, hfovDeg) {
  return widthPx / 2 / Math.tan((hfovDeg * DEG) / 2);
}

/**
 * 相機座標系下，與準星夾角 (yaw, pitch) 的點投影到螢幕的偏移（像素，相對畫面中心）。
 * yaw 正值向右，pitch 正值向上；回傳 y 為螢幕座標（向下為正）。
 * 角度 ≥ 90° 時不在畫面內，回傳 null。
 */
export function angleToScreenOffset(yawDeg, pitchDeg, widthPx, hfovDeg) {
  if (Math.abs(yawDeg) >= 90 || Math.abs(pitchDeg) >= 90) return null;
  const f = focalLengthPx(widthPx, hfovDeg);
  // 方向向量：先 yaw 後 pitch
  const y = yawDeg * DEG;
  const p = pitchDeg * DEG;
  const dx = Math.sin(y) * Math.cos(p);
  const dy = Math.sin(p);
  const dz = Math.cos(y) * Math.cos(p);
  if (dz <= 0) return null;
  return { x: (f * dx) / dz, y: (-f * dy) / dz };
}

/** 螢幕偏移（像素）→ 相對準星的 yaw / pitch 角度（度）。 */
export function screenOffsetToAngle(xPx, yPx, widthPx, hfovDeg) {
  const f = focalLengthPx(widthPx, hfovDeg);
  const yaw = Math.atan2(xPx, f);
  const pitch = Math.atan2(-yPx, Math.hypot(xPx, f));
  return { yaw: yaw / DEG, pitch: pitch / DEG };
}

/** 兩個視線方向 (yaw, pitch) 之間的大圓夾角（度），用於大角度/高仰角時的精確徑向誤差。 */
export function angularDistance(yaw1, pitch1, yaw2, pitch2) {
  const p1 = pitch1 * DEG, p2 = pitch2 * DEG, dy = (yaw2 - yaw1) * DEG;
  const c = Math.sin(p1) * Math.sin(p2) + Math.cos(p1) * Math.cos(p2) * Math.cos(dy);
  return Math.acos(Math.min(1, Math.max(-1, c))) / DEG;
}

/** 目標實際大小 → 視角大小（度）。例如頭部寬度 / 距離。 */
export function angularSize(sizeUnits, distanceUnits) {
  return (2 * Math.atan(sizeUnits / 2 / distanceUnits)) / DEG;
}

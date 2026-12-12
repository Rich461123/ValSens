import { describe, it, assertClose, assertEqual, assertTrue } from './runner.js';
import * as P from './core/projection.js';

describe('FOV 換算', () => {
  it('103° 水平 @ 16:9 → 垂直 ≈ 70.53°', () => assertClose(P.VALORANT_VFOV, 70.5328, 1e-3));
  it('verticalFov / horizontalFov 互為反函數', () =>
    assertClose(P.horizontalFov(P.verticalFov(103, 16 / 9), 16 / 9), 103, 1e-9));
  it('長寬比 1 時水平 = 垂直', () => assertClose(P.verticalFov(90, 1), 90, 1e-9));
});

describe('角度 ↔ 螢幕座標', () => {
  const W = 1920, H = 103;
  it('0° 位於畫面中心', () => {
    const o = P.angleToScreenOffset(0, 0, W, H);
    assertClose(o.x, 0, 1e-9); assertClose(o.y, 0, 1e-9);
  });
  it('半個 FOV（51.5°）落在畫面右緣', () => assertClose(P.angleToScreenOffset(51.5, 0, W, H).x, W / 2, 1e-6));
  it('pitch 正值（向上）→ 螢幕 y 為負', () => assertTrue(P.angleToScreenOffset(0, 10, W, H).y < 0));
  it('反投影一致（多點）', () => {
    for (const [yaw, pitch] of [[3, 0], [-20, 5], [40, -15], [0.2, 0.1]]) {
      const o = P.angleToScreenOffset(yaw, pitch, W, H);
      const a = P.screenOffsetToAngle(o.x, o.y, W, H);
      assertClose(a.yaw, yaw, 1e-9, `yaw ${yaw}`);
      assertClose(a.pitch, pitch, 1e-9, `pitch ${pitch}`);
    }
  });
  it('≥ 90° 不可見', () => assertEqual(P.angleToScreenOffset(95, 0, W, H), null));
});

describe('大圓夾角', () => {
  it('同 pitch 0 時等於 yaw 差', () => assertClose(P.angularDistance(0, 0, 30, 0), 30, 1e-9));
  it('純 pitch 差', () => assertClose(P.angularDistance(10, 0, 10, 4), 4, 1e-9));
  it('小角度近似 sqrt(dx²+dy²)', () =>
    assertClose(P.angularDistance(0, 0, 0.3, 0.4), 0.5, 1e-4));
});

describe('視角大小', () => {
  it('寬 2、距離 1 → 90°', () => assertClose(P.angularSize(2, 1), 90, 1e-9));
});

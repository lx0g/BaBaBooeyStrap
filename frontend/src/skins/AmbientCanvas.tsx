import { useEffect, useLayoutEffect, useRef } from 'react';
import type { AnimationIntensity, UiStyle } from '../bridge/types';
import type { SkinPaletteTokens } from './tokens';

interface AmbientCanvasProps {
  skin: UiStyle;
  intensity: AnimationIntensity;
  isLight: boolean;
  tokens: SkinPaletteTokens;
  igniteTick: number;
}

interface Particle {
  x: number;
  y: number;
  vx: number;
  vy: number;
  r: number;
  alpha: number;
  hueShift: number;
}

function syncParticleCount(particles: Particle[], targetCount: number, width: number, height: number) {
  if (particles.length > targetCount) particles.length = targetCount;
  while (particles.length < targetCount) {
    particles.push({
      x: Math.random() * width,
      y: Math.random() * height,
      vx: (Math.random() - 0.5) * 0.32,
      vy: (Math.random() - 0.5) * 0.32,
      r: 1 + Math.random() * 1.9,
      alpha: 0.16 + Math.random() * 0.38,
      hueShift: Math.random(),
    });
  }
}

export function AmbientCanvas({ skin, intensity, isLight, tokens, igniteTick }: AmbientCanvasProps) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const configRef = useRef({ skin, intensity, isLight, tokens });
  configRef.current = { skin, intensity, isLight, tokens };
  const phaseRef = useRef(0);
  const particlesRef = useRef<Particle[]>([]);
  const syncPlaybackRef = useRef<(() => void) | null>(null);
  const pointerRef = useRef({ x: -999, y: -999, active: false });
  const shockwavesRef = useRef<{ x: number; y: number; r: number; alpha: number }[]>([]);

  useEffect(() => {
    if (igniteTick > 0 && configRef.current.intensity !== 'Reduced') {
      const canvas = canvasRef.current;
      const w = canvas?.clientWidth || window.innerWidth;
      const h = canvas?.clientHeight || window.innerHeight;
      shockwavesRef.current.push({ x: w * 0.5, y: h * 0.34, r: 16, alpha: 0.9 });
    }
  }, [igniteTick]);

  useEffect(() => {
    const onMove = (e: PointerEvent) => {
      pointerRef.current = { x: e.clientX, y: e.clientY, active: true };
    };
    const onLeave = () => {
      pointerRef.current.active = false;
    };
    window.addEventListener('pointermove', onMove, { passive: true });
    window.addEventListener('pointerleave', onLeave);
    return () => {
      window.removeEventListener('pointermove', onMove);
      window.removeEventListener('pointerleave', onLeave);
    };
  }, []);

  useLayoutEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    let rafId: number | null = null;
    let previousTime: number | null = null;
    let width = 0;
    let height = 0;

    const resize = () => {
      const dpr = Math.min(window.devicePixelRatio || 1, 2);
      width = canvas.parentElement?.clientWidth || window.innerWidth;
      height = canvas.parentElement?.clientHeight || window.innerHeight;
      const nextW = Math.max(1, Math.floor(width * dpr));
      const nextH = Math.max(1, Math.floor(height * dpr));
      if (canvas.width !== nextW || canvas.height !== nextH) {
        canvas.width = nextW;
        canvas.height = nextH;
      }
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    };
    resize();

    const drawStaticBackdrop = () => {
      const { tokens, isLight } = configRef.current;
      ctx.clearRect(0, 0, width, height);
      const g1 = ctx.createRadialGradient(width * 0.18, height * 0.18, 20, width * 0.18, height * 0.18, width * 0.55);
      g1.addColorStop(0, hexAlpha(tokens.blob1, isLight ? 0.14 : 0.24));
      g1.addColorStop(1, 'transparent');
      ctx.fillStyle = g1;
      ctx.fillRect(0, 0, width, height);

      const g2 = ctx.createRadialGradient(width * 0.85, height * 0.78, 20, width * 0.85, height * 0.78, width * 0.5);
      g2.addColorStop(0, hexAlpha(tokens.blob2, isLight ? 0.12 : 0.2));
      g2.addColorStop(1, 'transparent');
      ctx.fillStyle = g2;
      ctx.fillRect(0, 0, width, height);
    };

    const frame = (now: number) => {
      const { skin, intensity, isLight, tokens } = configRef.current;
      const dt = previousTime === null ? 0 : (now - previousTime) / 1000;
      previousTime = now;
      if (document.hidden) {
        rafId = requestAnimationFrame(frame);
        return;
      }

      const speedMult = intensity === 'MaxKinetic' ? 1.55 : 1;
      phaseRef.current += Math.min(dt, 0.1) * speedMult;
      const t = phaseRef.current;
      const particles = particlesRef.current;
      syncParticleCount(particles, intensity === 'MaxKinetic' ? 56 : 28, width, height);
      ctx.clearRect(0, 0, width, height);

      const mx = pointerRef.current.active ? pointerRef.current.x : width * 0.5;
      const my = pointerRef.current.active ? pointerRef.current.y : height * 0.4;

      if (skin === 'AtelierEditorial') {
        // Architectural hairline grid + rotating orbital dial + cursor crosshair
        const step = 48;
        ctx.strokeStyle = isLight ? 'rgba(17,24,39,0.065)' : 'rgba(255,255,255,0.055)';
        ctx.lineWidth = 1;
        for (let x = step; x < width; x += step) {
          for (let y = step; y < height; y += step) {
            ctx.beginPath();
            ctx.moveTo(x - 3, y);
            ctx.lineTo(x + 3, y);
            ctx.moveTo(x, y - 3);
            ctx.lineTo(x, y + 3);
            ctx.stroke();
          }
        }

        const cx = width * 0.78;
        const cy = height * 0.36;
        const baseR = Math.min(width, height) * 0.24;
        ctx.save();
        ctx.translate(cx, cy);
        ctx.rotate(t * 0.08);
        ctx.strokeStyle = hexAlpha(tokens.accent, isLight ? 0.18 : 0.22);
        ctx.setLineDash([4, 8]);
        ctx.beginPath();
        ctx.arc(0, 0, baseR, 0, Math.PI * 2);
        ctx.stroke();

        ctx.rotate(-t * 0.15);
        ctx.setLineDash([18, 12]);
        ctx.strokeStyle = hexAlpha(tokens.accentSecondary, isLight ? 0.15 : 0.2);
        ctx.beginPath();
        ctx.arc(0, 0, baseR * 0.72, 0, Math.PI * 2);
        ctx.stroke();
        ctx.restore();

        if (pointerRef.current.active) {
          ctx.strokeStyle = hexAlpha(tokens.accent, isLight ? 0.18 : 0.24);
          ctx.lineWidth = 1;
          ctx.beginPath();
          ctx.moveTo(mx, 0);
          ctx.lineTo(mx, height);
          ctx.moveTo(0, my);
          ctx.lineTo(width, my);
          ctx.stroke();

          ctx.fillStyle = hexAlpha(tokens.accent, 0.7);
          ctx.font = '10px Cascadia Code, Consolas, monospace';
          ctx.fillText(`X:${String(Math.round(mx)).padStart(4, '0')} Y:${String(Math.round(my)).padStart(4, '0')}`, mx + 8, my - 8);
        }
      } else if (skin === 'LiquidSpatial') {
        // Multi-depth iridescent bokeh spheres with cursor parallax
        const pxOffset = (mx / Math.max(1, width) - 0.5) * 34;
        const pyOffset = (my / Math.max(1, height) - 0.5) * 34;

        const orbs = [
          { x: width * 0.22 + Math.sin(t * 0.35) * 55 + pxOffset * 0.8, y: height * 0.24 + Math.cos(t * 0.28) * 40 + pyOffset * 0.8, r: Math.max(240, width * 0.32), c: tokens.blob1, a: isLight ? 0.22 : 0.34 },
          { x: width * 0.78 + Math.cos(t * 0.3) * 60 - pxOffset * 0.6, y: height * 0.32 + Math.sin(t * 0.4) * 50 - pyOffset * 0.6, r: Math.max(220, width * 0.28), c: tokens.blob2, a: isLight ? 0.18 : 0.30 },
          { x: width * 0.52 + Math.sin(t * 0.22) * 70 + pxOffset * 0.4, y: height * 0.82 + Math.cos(t * 0.32) * 45 + pyOffset * 0.4, r: Math.max(260, width * 0.35), c: tokens.blob3, a: isLight ? 0.16 : 0.26 },
        ];

        for (const orb of orbs) {
          const grad = ctx.createRadialGradient(orb.x, orb.y, 10, orb.x, orb.y, orb.r);
          grad.addColorStop(0, hexAlpha(orb.c, orb.a));
          grad.addColorStop(0.55, hexAlpha(orb.c, orb.a * 0.35));
          grad.addColorStop(1, 'transparent');
          ctx.fillStyle = grad;
          ctx.beginPath();
          ctx.arc(orb.x, orb.y, orb.r, 0, Math.PI * 2);
          ctx.fill();
        }
      } else {
        // ObsidianFlow: kinetic aurora ribbons + stardust + mouse glow + constellation links in MaxKinetic
        const pxOffset = (mx / Math.max(1, width) - 0.5) * 26;
        const pyOffset = (my / Math.max(1, height) - 0.5) * 26;

        const blobs = [
          { x: width * 0.24 + Math.sin(t * 0.38) * 65 + pxOffset, y: height * 0.22 + Math.cos(t * 0.29) * 45 + pyOffset, r: width * 0.42, c: tokens.blob1, a: isLight ? 0.16 : 0.26 },
          { x: width * 0.82 + Math.cos(t * 0.31) * 55 - pxOffset * 0.7, y: height * 0.72 + Math.sin(t * 0.27) * 50 - pyOffset * 0.7, r: width * 0.38, c: tokens.blob2, a: isLight ? 0.14 : 0.22 },
          { x: width * 0.55 + Math.sin(t * 0.2) * 80, y: height * 0.45 + Math.cos(t * 0.24) * 60, r: width * 0.3, c: tokens.blob3, a: isLight ? 0.08 : 0.14 },
        ];
        for (const b of blobs) {
          const g = ctx.createRadialGradient(b.x, b.y, 0, b.x, b.y, b.r);
          g.addColorStop(0, hexAlpha(b.c, b.a));
          g.addColorStop(1, 'transparent');
          ctx.fillStyle = g;
          ctx.fillRect(0, 0, width, height);
        }

        if (pointerRef.current.active) {
          const cursorGlow = ctx.createRadialGradient(mx, my, 0, mx, my, intensity === 'MaxKinetic' ? 240 : 170);
          cursorGlow.addColorStop(0, hexAlpha(tokens.accent, isLight ? 0.09 : 0.14));
          cursorGlow.addColorStop(1, 'transparent');
          ctx.fillStyle = cursorGlow;
          ctx.fillRect(0, 0, width, height);
        }

        for (let i = 0; i < particles.length; i++) {
          const p = particles[i];
          p.x += p.vx * speedMult;
          p.y += p.vy * speedMult;
          if (p.x < 0) p.x = width;
          if (p.x > width) p.x = 0;
          if (p.y < 0) p.y = height;
          if (p.y > height) p.y = 0;

          if (pointerRef.current.active) {
            const dx = mx - p.x;
            const dy = my - p.y;
            const dist = Math.hypot(dx, dy);
            if (dist > 12 && dist < 160) {
              p.x += (dx / dist) * 0.25 * speedMult;
              p.y += (dy / dist) * 0.25 * speedMult;
            }
          }

          ctx.fillStyle = hexAlpha(p.hueShift > 0.5 ? tokens.accent : tokens.accentSecondary, isLight ? p.alpha * 0.7 : p.alpha);
          ctx.beginPath();
          ctx.arc(p.x, p.y, p.r, 0, Math.PI * 2);
          ctx.fill();

          if (intensity === 'MaxKinetic') {
            for (let j = i + 1; j < particles.length; j++) {
              const p2 = particles[j];
              const d = Math.hypot(p.x - p2.x, p.y - p2.y);
              if (d < 92) {
                ctx.strokeStyle = hexAlpha(tokens.accent, (1 - d / 92) * (isLight ? 0.12 : 0.18));
                ctx.lineWidth = 0.8;
                ctx.beginPath();
                ctx.moveTo(p.x, p.y);
                ctx.lineTo(p2.x, p2.y);
                ctx.stroke();
              }
            }
          }
        }
      }

      // Render kinetic ignition shockwaves across all active animated skins
      for (let i = shockwavesRef.current.length - 1; i >= 0; i--) {
        const sw = shockwavesRef.current[i];
        sw.r += 16 * speedMult;
        sw.alpha *= 0.94;
        ctx.strokeStyle = hexAlpha(tokens.accent, sw.alpha);
        ctx.lineWidth = 2.5;
        ctx.beginPath();
        ctx.arc(sw.x, sw.y, sw.r, 0, Math.PI * 2);
        ctx.stroke();
        if (sw.alpha < 0.03) shockwavesRef.current.splice(i, 1);
      }

      rafId = requestAnimationFrame(frame);
    };

    syncPlaybackRef.current = () => {
      if (configRef.current.intensity === 'Reduced') {
        if (rafId !== null) cancelAnimationFrame(rafId);
        rafId = null;
        previousTime = null;
        drawStaticBackdrop();
      } else if (rafId === null) {
        rafId = requestAnimationFrame(frame);
      }
    };

    const onResize = () => {
      resize();
      if (configRef.current.intensity === 'Reduced') drawStaticBackdrop();
    };
    window.addEventListener('resize', onResize);
    return () => {
      syncPlaybackRef.current = null;
      if (rafId !== null) cancelAnimationFrame(rafId);
      window.removeEventListener('resize', onResize);
    };
  }, []);

  useLayoutEffect(() => {
    syncPlaybackRef.current?.();
  }, [skin, intensity, isLight, tokens]);

  return (
    <canvas
      ref={canvasRef}
      aria-hidden="true"
      className="pointer-events-none fixed inset-0 h-full w-full"
      style={{ zIndex: 0 }}
    />
  );
}

function hexAlpha(hex: string, alpha: number): string {
  const clean = hex.replace('#', '');
  const pr = parseInt(clean.slice(0, 2), 16);
  const pg = parseInt(clean.slice(2, 4), 16);
  const pb = parseInt(clean.slice(4, 6), 16);
  const r = Number.isNaN(pr) ? 139 : pr;
  const g = Number.isNaN(pg) ? 92 : pg;
  const b = Number.isNaN(pb) ? 246 : pb;
  return `rgba(${r}, ${g}, ${b}, ${Math.max(0, Math.min(1, alpha)).toFixed(3)})`;
}

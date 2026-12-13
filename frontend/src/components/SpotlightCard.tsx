import type { ReactNode, PointerEvent as ReactPointerEvent } from 'react';
import { motion } from 'framer-motion';
import type { AnimationIntensity, UiStyle } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';

interface SpotlightCardProps {
  children: ReactNode;
  className?: string;
  skin: UiStyle;
  intensity: AnimationIntensity;
  delay?: number;
  tilt?: boolean;
  onClick?: () => void;
}

export function SpotlightCard({
  children,
  className = '',
  skin,
  intensity,
  delay = 0,
  tilt = false,
  onClick,
}: SpotlightCardProps) {
  const spring = getSpringConfig(skin);
  const reduced = intensity === 'Reduced';

  const handleMove = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (reduced) return;
    const el = e.currentTarget;
    const rect = el.getBoundingClientRect();
    const x = e.clientX - rect.left;
    const y = e.clientY - rect.top;
    el.style.setProperty('--mx', `${x}px`);
    el.style.setProperty('--my', `${y}px`);
    el.style.setProperty('--spot-hover-opacity', '1');

    if (tilt && (intensity === 'MaxKinetic' || skin === 'LiquidSpatial')) {
      const rx = ((y / rect.height) - 0.5) * (intensity === 'MaxKinetic' ? -5 : -2.5);
      const ry = ((x / rect.width) - 0.5) * (intensity === 'MaxKinetic' ? 5 : 2.5);
      el.style.transform = `perspective(900px) rotateX(${rx.toFixed(2)}deg) rotateY(${ry.toFixed(2)}deg)`;
    }
  };

  const handleLeave = (e: ReactPointerEvent<HTMLDivElement>) => {
    const el = e.currentTarget;
    el.style.setProperty('--spot-hover-opacity', '0');
    el.style.transform = '';
  };

  return (
    <motion.div
      initial={reduced ? false : { opacity: 0, y: skin === 'AtelierEditorial' ? 8 : 14, scale: 0.985 }}
      animate={{ opacity: 1, y: 0, scale: 1 }}
      transition={reduced ? { duration: 0.08 } : { ...spring, delay }}
      onPointerMove={handleMove}
      onPointerLeave={handleLeave}
      onClick={onClick}
      style={{
        backgroundColor: 'var(--ui-surface)',
      }}
      className={`spotlight-card transition-transform duration-150 ${onClick ? 'cursor-pointer' : ''} ${className}`}
    >
      {children}
    </motion.div>
  );
}

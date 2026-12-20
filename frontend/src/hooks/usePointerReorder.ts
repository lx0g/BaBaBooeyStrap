import {
  useCallback,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type KeyboardEvent as ReactKeyboardEvent,
  type PointerEvent as ReactPointerEvent,
} from 'react';
import { animate, useMotionValue, type AnimationPlaybackControls, type MotionStyle } from 'framer-motion';
import type { UiStyle } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';

interface SlotRect {
  left: number;
  top: number;
  width: number;
  height: number;
}

interface DragSession {
  id: string;
  initialIndex: number;
  currentIndex: number;
  startLocalX: number;
  startLocalY: number;
  lastClientX: number;
  lastClientY: number;
  originOrder: string[];
  slotRects: SlotRect[];
  previousCursor: string;
  pointerId: number;
}

interface UsePointerReorderOptions<T extends { id: string }> {
  items: T[];
  skin: UiStyle;
  reduced: boolean;
  disabled?: boolean;
  axis?: 'both' | 'y';
  onCommitMove: (id: string, delta: number) => Promise<void> | void;
}

const SWAP_HYSTERESIS_PX = 8;

function moveArrayItem<T>(list: readonly T[], fromIndex: number, toIndex: number): T[] {
  const next = list.slice();
  const [moved] = next.splice(fromIndex, 1);
  next.splice(toIndex, 0, moved);
  return next;
}

function getPointerLocal(container: HTMLElement, clientX: number, clientY: number) {
  const rect = container.getBoundingClientRect();
  return {
    x: clientX - rect.left - container.clientLeft + container.scrollLeft,
    y: clientY - rect.top - container.clientTop + container.scrollTop,
  };
}

function findClosestSlot(slotRects: readonly SlotRect[], centerX: number, centerY: number, currentIndex: number, axis: 'both' | 'y') {
  let bestIndex = currentIndex;
  const distTo = (slot: SlotRect) => {
    const cx = slot.left + slot.width / 2;
    const cy = slot.top + slot.height / 2;
    return axis === 'y' ? Math.abs(centerY - cy) : Math.hypot(centerX - cx, centerY - cy);
  };

  let bestDist = distTo(slotRects[currentIndex]);
  const currentDist = bestDist;

  for (let i = 0; i < slotRects.length; i++) {
    if (i === currentIndex) continue;
    const d = distTo(slotRects[i]);
    if (d < bestDist) {
      bestDist = d;
      bestIndex = i;
    }
  }

  return bestIndex !== currentIndex && bestDist < currentDist - SWAP_HYSTERESIS_PX
    ? bestIndex
    : currentIndex;
}

export function usePointerReorder<T extends { id: string }>({
  items,
  skin,
  reduced,
  disabled = false,
  axis = 'both',
  onCommitMove,
}: UsePointerReorderOptions<T>) {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const itemRefs = useRef(new Map<string, HTMLElement>());
  const sessionRef = useRef<DragSession | null>(null);
  const activeIdRef = useRef<string | null>(null);
  const commitSeqRef = useRef(0);
  const settleControlsRef = useRef<AnimationPlaybackControls[]>([]);
  const listenersCleanupRef = useRef<(() => void) | null>(null);

  const [orderedIds, setOrderedIds] = useState<string[] | null>(null);
  const [activeId, setActiveId] = useState<string | null>(null);
  const [settlingId, setSettlingId] = useState<string | null>(null);

  const dragX = useMotionValue(0);
  const dragY = useMotionValue(0);
  const dragScale = useMotionValue(1);

  const spring = useMemo(() => getSpringConfig(skin), [skin]);
  const layoutTransition = useMemo(
    () => (reduced ? { duration: 0.08 } : spring),
    [reduced, spring],
  );

  const onCommitMoveRef = useRef(onCommitMove);
  onCommitMoveRef.current = onCommitMove;
  const reducedRef = useRef(reduced);
  reducedRef.current = reduced;
  const springRef = useRef(spring);
  springRef.current = spring;

  const stopSettleAnimations = useCallback(() => {
    for (const control of settleControlsRef.current) {
      control.stop();
    }
    settleControlsRef.current = [];
  }, []);

  const orderedItems = useMemo(() => {
    if (!orderedIds) return items;
    const byId = new Map(items.map((item) => [item.id, item]));
    const result: T[] = [];
    for (const id of orderedIds) {
      const found = byId.get(id);
      if (found) {
        result.push(found);
        byId.delete(id);
      }
    }
    for (const remaining of byId.values()) {
      result.push(remaining);
    }
    return result;
  }, [items, orderedIds]);

  const orderedItemsRef = useRef(orderedItems);
  orderedItemsRef.current = orderedItems;

  const syncDraggedTransform = useCallback((session: DragSession) => {
    const container = containerRef.current;
    if (!container) return;
    const local = getPointerLocal(container, session.lastClientX, session.lastClientY);
    const originSlot = session.slotRects[session.initialIndex];
    const currentSlot = session.slotRects[session.currentIndex];
    const dx = local.x - session.startLocalX;
    const dy = local.y - session.startLocalY;

    dragX.set(originSlot.left - currentSlot.left + dx);
    dragY.set(originSlot.top - currentSlot.top + dy);
  }, [dragX, dragY]);

  useLayoutEffect(() => {
    const session = sessionRef.current;
    if (session) {
      syncDraggedTransform(session);
    }
  }, [orderedIds, syncDraggedTransform]);

  const finishDrag = useCallback((cancelled: boolean) => {
    listenersCleanupRef.current?.();
    listenersCleanupRef.current = null;

    const session = sessionRef.current;
    if (!session) return;
    sessionRef.current = null;
    activeIdRef.current = null;
    document.body.style.cursor = session.previousCursor;

    const delta = cancelled ? 0 : session.currentIndex - session.initialIndex;
    setActiveId(null);
    setSettlingId(session.id);

    const transition = reducedRef.current ? { duration: 0.08 } : springRef.current;
    stopSettleAnimations();

    if (cancelled && session.currentIndex !== session.initialIndex) {
      session.currentIndex = session.initialIndex;
      syncDraggedTransform(session);
    }

    const xAnim = animate(dragX, 0, transition);
    const yAnim = animate(dragY, 0, transition);
    const scaleAnim = animate(dragScale, 1, transition);
    settleControlsRef.current = [xAnim, yAnim, scaleAnim];

    void Promise.all([xAnim, yAnim, scaleAnim]).then(() => {
      if (settleControlsRef.current.length > 0 && settleControlsRef.current[0] === xAnim) {
        settleControlsRef.current = [];
        setSettlingId(null);
      }
    });

    if (delta === 0) {
      setOrderedIds(null);
      return;
    }

    const seq = ++commitSeqRef.current;
    void Promise.resolve(onCommitMoveRef.current(session.id, delta)).finally(() => {
      if (commitSeqRef.current === seq && activeIdRef.current === null) {
        setOrderedIds(null);
      }
    });
  }, [dragScale, dragX, dragY, stopSettleAnimations, syncDraggedTransform]);

  useEffect(() => {
    return () => {
      listenersCleanupRef.current?.();
      stopSettleAnimations();
      if (sessionRef.current) {
        document.body.style.cursor = sessionRef.current.previousCursor;
        sessionRef.current = null;
      }
    };
  }, [stopSettleAnimations]);

  const startDrag = useCallback((id: string, e: ReactPointerEvent<HTMLElement>) => {
    if (disabled || e.button !== 0 || orderedItemsRef.current.length <= 1) return;
    const container = containerRef.current;
    if (!container) return;

    const currentItems = orderedItemsRef.current;
    const initialIndex = currentItems.findIndex((item) => item.id === id);
    if (initialIndex < 0) return;

    const slotRects: SlotRect[] = [];
    for (const item of currentItems) {
      const el = itemRefs.current.get(item.id);
      if (!el) return;
      slotRects.push({
        left: el.offsetLeft,
        top: el.offsetTop,
        width: el.offsetWidth,
        height: el.offsetHeight,
      });
    }

    e.preventDefault();
    e.stopPropagation();

    stopSettleAnimations();
    setSettlingId(null);
    dragX.jump(0);
    dragY.jump(0);
    dragScale.jump(1);

    const startLocal = getPointerLocal(container, e.clientX, e.clientY);
    const originOrder = currentItems.map((item) => item.id);

    const session: DragSession = {
      id,
      initialIndex,
      currentIndex: initialIndex,
      startLocalX: startLocal.x,
      startLocalY: startLocal.y,
      lastClientX: e.clientX,
      lastClientY: e.clientY,
      originOrder,
      slotRects,
      previousCursor: document.body.style.cursor,
      pointerId: e.pointerId,
    };

    sessionRef.current = session;
    activeIdRef.current = id;
    document.body.style.cursor = 'grabbing';

    setActiveId(id);
    setOrderedIds(originOrder);

    if (!reducedRef.current) {
      settleControlsRef.current = [animate(dragScale, 1.022, springRef.current)];
    }

    const handleMove = (ev: PointerEvent) => {
      const current = sessionRef.current;
      if (!current || ev.pointerId !== current.pointerId) return;
      const host = containerRef.current;
      if (!host) return;

      current.lastClientX = ev.clientX;
      current.lastClientY = ev.clientY;

      const local = getPointerLocal(host, ev.clientX, ev.clientY);
      const originSlot = current.slotRects[current.initialIndex];
      const dx = local.x - current.startLocalX;
      const dy = local.y - current.startLocalY;

      const centerX = originSlot.left + originSlot.width / 2 + dx;
      const centerY = originSlot.top + originSlot.height / 2 + dy;
      const nextIndex = findClosestSlot(current.slotRects, centerX, centerY, current.currentIndex, axis);

      syncDraggedTransform(current);

      if (nextIndex !== current.currentIndex) {
        current.currentIndex = nextIndex;
        setOrderedIds(moveArrayItem(current.originOrder, current.initialIndex, nextIndex));
      }
    };

    const handleUp = (ev: PointerEvent) => {
      if (sessionRef.current?.pointerId === ev.pointerId) {
        finishDrag(false);
      }
    };

    const handleCancel = (ev: PointerEvent) => {
      if (sessionRef.current?.pointerId === ev.pointerId) {
        finishDrag(true);
      }
    };

    window.addEventListener('pointermove', handleMove);
    window.addEventListener('pointerup', handleUp);
    window.addEventListener('pointercancel', handleCancel);
    listenersCleanupRef.current = () => {
      window.removeEventListener('pointermove', handleMove);
      window.removeEventListener('pointerup', handleUp);
      window.removeEventListener('pointercancel', handleCancel);
    };
  }, [axis, disabled, dragScale, dragX, dragY, finishDrag, stopSettleAnimations, syncDraggedTransform]);

  const registerItemRef = useCallback((id: string) => (el: HTMLElement | null) => {
    if (el) itemRefs.current.set(id, el);
    else itemRefs.current.delete(id);
  }, []);

  const getItemProps = useCallback((id: string, baseStyle: CSSProperties = {}) => {
    const isDragging = activeId === id;
    const isSettling = settlingId === id;
    const isLifted = isDragging || isSettling;

    const style: MotionStyle = {
      ...baseStyle,
      position: 'relative',
      ...(isLifted ? { x: dragX, y: dragY, scale: dragScale, zIndex: isDragging ? 40 : 30 } : {}),
      ...(isDragging
        ? {
            borderColor: 'var(--ui-accent)',
            boxShadow: '0 22px 48px -12px rgba(0, 0, 0, 0.55), 0 0 0 1px var(--ui-accent)',
            backdropFilter: 'var(--ui-blur)',
          }
        : {}),
    };

    return {
      ref: registerItemRef(id),
      layout: isLifted ? (false as const) : ('position' as const),
      transition: isLifted ? { duration: 0 } : layoutTransition,
      style,
      'data-dragging': isDragging ? 'true' : undefined,
    };
  }, [activeId, dragScale, dragX, dragY, layoutTransition, registerItemRef, settlingId]);

  const getHandleProps = useCallback((id: string, index: number, total: number) => ({
    onPointerDown: (e: ReactPointerEvent<HTMLElement>) => startDrag(id, e),
    onKeyDown: (e: ReactKeyboardEvent<HTMLElement>) => {
      if (disabled || total <= 1) return;
      const moveBack = e.key === 'ArrowUp' || (axis === 'both' && e.key === 'ArrowLeft');
      const moveForward = e.key === 'ArrowDown' || (axis === 'both' && e.key === 'ArrowRight');
      if (moveBack && index > 0) {
        e.preventDefault();
        void onCommitMoveRef.current(id, -1);
      } else if (moveForward && index < total - 1) {
        e.preventDefault();
        void onCommitMoveRef.current(id, 1);
      }
    },
  }), [axis, disabled, startDrag]);

  return {
    containerRef,
    orderedItems,
    activeId,
    getItemProps,
    getHandleProps,
  };
}

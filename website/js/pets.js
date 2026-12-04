// Hosts the original Luma web renderer (../luma/luma.js) inside bounded page stages.
// Only the host lives here; the renderer, its motion and the atlas are the author's originals.
import {Luma} from '../luma/luma.js';

const clamp = (value, min, max) => Math.max(min, Math.min(max, value));
const between = (min, max) => min + Math.random() * (max - min);
const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)');
const hosts = new Set();

document.addEventListener('visibilitychange', () => {
  for (const host of hosts) host.sync();
});
reducedMotion.addEventListener('change', () => {
  for (const host of hosts) host.setReduced(reducedMotion.matches);
});

// Same direct placement the original site host performs once the atlas is ready.
function place(luma, x, y) {
  luma.action = null;
  luma.move = null;
  luma.x = x;
  luma.y = y;
  luma.positioned = true;
  luma.parked = false;
  luma.actor.style.visibility = '';
  luma.actor.dataset.escaping = 'false';
  luma.render();
}

function mount(shell) {
  const stage = shell.querySelector('[data-luma-stage]');
  const luma = new Luma(stage);

  // luma.js was written for a full-viewport overlay and treats clientX/clientY as stage
  // coordinates. Here each stage sits inside the page, so translate the pointer first.
  document.removeEventListener('pointermove', luma.onPointer);
  const lookAt = luma.onPointer;
  luma.onPointer = event => {
    const box = stage.getBoundingClientRect();
    lookAt({clientX: event.clientX - box.left, clientY: event.clientY - box.top});
  };
  document.addEventListener('pointermove', luma.onPointer, {passive: true});

  let inView = false;
  const host = {
    shell,
    stage,
    luma,
    onReduced: null,
    onVisible: null,
    // Animate only while the tab is visible and the stage is on screen.
    sync() {
      if (document.hidden || !inView) luma.suspend();
      else luma.resume();
    },
    setReduced(value) {
      luma.configure('reduced', value);
      host.onReduced?.(value);
    },
  };
  new IntersectionObserver(entries => {
    inView = entries[entries.length - 1].isIntersecting;
    host.sync();
    host.onVisible?.(inView);
  }, {rootMargin: '96px 0px'}).observe(stage);
  hosts.add(host);
  host.ready = luma.ready.then(() => {
    host.sync();
    return host;
  });
  host.ready.catch(() => {});
  return host;
}

export function mountHeroPet(shell) {
  const host = mount(shell);
  const {luma, stage} = host;
  const bubble = shell.querySelector('[data-luma-bubble]');
  const buttons = [...shell.querySelectorAll('[data-luma-play]')];
  const cssSize = () => parseFloat(getComputedStyle(stage).getPropertyValue('--pet-size')) || 200;
  // Centred and low in the stage, leaving the vertical room the dance choreography needs.
  const home = () => ({
    x: Math.max(8, (luma.w - luma.options.size) / 2),
    y: Math.max(12, luma.h - luma.petH - 58),
  });
  const goHome = () => {
    const spot = home();
    place(luma, spot.x, spot.y);
  };
  let ready = false;
  let introDone = false;
  let nextIdle = 0;
  let lastInteraction = 0;

  luma.configure('size', cssSize());
  new ResizeObserver(() => {
    const size = cssSize();
    if (Math.abs(size - luma.options.size) < 0.5) return;
    luma.configure('size', size);
    if (ready) goHome();
  }).observe(stage);

  const noteInteraction = () => {
    lastInteraction = luma.time;
    if (luma.state === 'sleep') luma.play('wake');
  };
  for (const type of ['pointerdown', 'pointermove', 'keydown']) {
    document.addEventListener(type, noteInteraction, {passive: true});
  }

  // The buttons call the renderer's real actions.
  for (const button of buttons) {
    button.addEventListener('click', () => luma.play(button.dataset.lumaPlay));
  }

  function wander() {
    const max = luma.w - luma.options.size - 8;
    if (max - 8 < 90) return false;
    for (let i = 0; i < 8; i++) {
      const x = between(8, max);
      if (Math.abs(x - luma.x) >= 60) {
        luma.walk({x, y: home().y});
        return Boolean(luma.move);
      }
    }
    return false;
  }

  // "Host positions floating captions" (luma.js): keep the bubble above Luma, inside the stage.
  function placeBubble() {
    if (bubble.hidden) return;
    const width = bubble.offsetWidth;
    const height = bubble.offsetHeight;
    const x = clamp(luma.x + luma.options.size / 2 - width / 2, 8, Math.max(8, luma.w - width - 8));
    const y = Math.max(8, luma.y - height - 6);
    bubble.style.transform = `translate(${Math.round(x)}px, ${Math.round(y)}px)`;
  }

  // Rare ambient life, modelled on the original site host: never while Luma is busy, never with
  // reduced motion, and timed on Luma's own clock, which stops while the stage is off screen.
  luma.onFrame = time => {
    placeBubble();
    if (luma.options.reduced) return;
    const busy = luma.action || luma.move;
    if (!introDone) {
      if (time > 1100 && !busy) {
        introDone = true;
        nextIdle = time + between(16000, 26000);
        luma.play('wave');
      }
      return;
    }
    if (busy || luma.state !== 'idle' || time < nextIdle) return;
    nextIdle = time + between(18000, 42000);
    if (time - lastInteraction > 180000) {
      luma.play('sleep');
      return;
    }
    const roll = Math.random();
    if (roll < 0.5 && wander()) return;
    luma.play(roll < 0.8 ? 'shimmer' : Math.random() < 0.6 ? 'wave' : 'jump');
  };

  host.onReduced = () => {
    if (ready) goHome();
  };
  host.ready.then(() => {
    ready = true;
    goHome();
    for (const button of buttons) button.disabled = false;
  }).catch(() => {
    for (const button of buttons) button.disabled = true;
  });
  return host;
}

export function mountHauntedPet(scene) {
  const host = mount(scene.querySelector('.luma-shell'));
  const {luma, stage} = host;
  let ready = false;

  // The ghosts live on a 400x300 artboard centred on Luma; Luma scales with that artboard.
  const layout = () => {
    const width = scene.clientWidth;
    const height = scene.clientHeight;
    if (!width || !height) return;
    const size = Math.round(150 * clamp(width / 400, 0.6, 1.2));
    const petH = size * 208 / 192;
    // luma.js keeps a 148px-wide control dock and 44px below the pet inside its stage.
    const stageW = Math.max(size, 148) + 25;
    const stageH = Math.ceil(petH + 69);
    stage.style.width = `${stageW}px`;
    stage.style.height = `${stageH}px`;
    stage.style.left = `${Math.round(width / 2 - stageW / 2)}px`;
    stage.style.top = `${Math.round(height / 2 - 12.5 - petH / 2)}px`;
    if (Math.abs(size - luma.options.size) >= 0.5) luma.configure('size', size);
    if (ready) place(luma, (stageW - size) / 2, 12.5);
  };

  layout();
  new ResizeObserver(layout).observe(scene);
  host.onVisible = visible => scene.classList.toggle('is-paused', !visible);
  host.onReduced = layout;
  host.ready.then(() => {
    ready = true;
    layout();
  }).catch(() => {});
  return host;
}

export function mountSadPet(shell) {
  const host = mount(shell);
  const {luma, stage} = host;
  const size = 168;
  luma.configure('size', size);
  const settle = () => {
    place(luma, (stage.clientWidth - size) / 2, 12.5);
    luma.setState('error');
  };
  host.onReduced = settle;
  host.ready.then(settle).catch(() => {});
  return host;
}

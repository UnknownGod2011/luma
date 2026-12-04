// Luma website: screenshots, release details, the haunted-focus preview and the animated pets.
// No analytics and no third-party requests. Untrusted data (release.json) is only ever
// written with textContent.

const DEFAULT_FULL_DRAIN_MINUTES = 90;
const clamp = (value, min, max) => Math.max(min, Math.min(max, value));

let currentSha = null;
let copyStatus = null;
const copyTimers = new WeakMap();

initShots();
initRelease();
initHauntedPreview();
loadPets();

// Screenshots are added later by the developer. Each one is revealed once it loads; if it is
// missing, its whole figure is hidden so there is never a broken-image icon.
function initShots() {
  for (const img of document.querySelectorAll('figure.shot img')) {
    const figure = img.closest('figure');
    const layout = figure.closest('[data-shot-host]');
    const loaded = () => {
      figure.classList.add('is-loaded');
      layout?.classList.remove('no-shot');
    };
    const failed = () => {
      figure.hidden = true;
      layout?.classList.add('no-shot');
    };
    if (img.complete) {
      if (img.naturalWidth > 0) loaded();
      else failed();
    } else {
      img.addEventListener('load', loaded, {once: true});
      img.addEventListener('error', failed, {once: true});
    }
  }
}

// Release details come from /release.json. Size and SHA-256 are shown only when they are real
// values; "pending" (or anything malformed) renders "Release build in progress" instead.
async function initRelease() {
  if (!document.querySelector('[data-release]')) return;
  copyStatus = document.createElement('p');
  copyStatus.className = 'sr-only';
  copyStatus.setAttribute('role', 'status');
  document.body.append(copyStatus);
  document.addEventListener('click', onCopyClick);

  let release;
  try {
    const response = await fetch('/release.json', {cache: 'no-cache', headers: {Accept: 'application/json'}});
    if (!response.ok) throw new Error(`release.json: HTTP ${response.status}`);
    release = normalizeRelease(await response.json());
  } catch {
    showReleaseState('error');
    return;
  }
  currentSha = release.sha256;
  showReleaseState(release.sizeBytes && release.sha256 ? 'ready' : 'pending');
  fillRelease(release);
}

function cleanText(value, max) {
  if (typeof value !== 'string') return null;
  const text = value.trim();
  if (!text || text.toLowerCase() === 'pending') return null;
  return text.slice(0, max);
}

function normalizeRelease(raw) {
  const data = raw && typeof raw === 'object' ? raw : {};
  const version = cleanText(data.version, 40);
  const file = cleanText(data.file, 120);
  const sha256 = cleanText(data.sha256, 72);
  const published = cleanText(data.published, 40);
  const size = typeof data.sizeBytes === 'number' ? data.sizeBytes : Number.NaN;
  const date = published && /^\d{4}-\d{2}-\d{2}(?:T|$)/.test(published) ? new Date(published) : null;
  return {
    version: version && /^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$/.test(version) ? version : null,
    file: file && /^[\w.-]+\.exe$/i.test(file) ? file : null,
    sizeBytes: Number.isSafeInteger(size) && size > 0 ? size : null,
    sha256: sha256 && /^[0-9a-f]{64}$/i.test(sha256) ? sha256.toLowerCase() : null,
    published: date && !Number.isNaN(date.getTime()) ? date : null,
    os: cleanText(data.os, 80),
    arch: cleanText(data.arch, 20),
    notes: cleanText(data.notes, 280),
  };
}

function showReleaseState(state) {
  for (const element of document.querySelectorAll('[data-release] [data-rel-show]')) {
    const want = element.dataset.relShow;
    const known = want === 'known' && (state === 'pending' || state === 'ready');
    element.hidden = !(want === state || known);
  }
}

function fillRelease(release) {
  const size = release.sizeBytes ? formatSize(release.sizeBytes) : null;
  const published = release.published ? formatDate(release.published) : null;
  setField('version-label', release.version && `Version ${release.version}`);
  setField('version', release.version, true);
  setField('size', size);
  setField('size-exact', size && `${size} (${release.sizeBytes.toLocaleString('en-US')} bytes)`);
  setField('published-label', published && `Published ${published}`);
  setField('published', published, true);
  setField('sha256', release.sha256, true);
  setField('file', release.file, true);
  setField('system', [release.os, release.arch].filter(Boolean).join(', ') || null, true);
  setField('notes', release.notes);
  if (release.file) setField('verify-command', `Get-FileHash .\\${release.file} -Algorithm SHA256`);
}

// Fills every [data-rel=name]. Missing values hide the element, or its whole fact row.
function setField(name, value, hideRow = false) {
  for (const element of document.querySelectorAll(`[data-release] [data-rel="${name}"]`)) {
    const target = hideRow ? element.closest('.release-facts > div') || element : element;
    if (value) {
      element.textContent = value;
      element.hidden = false;
    } else {
      element.textContent = '';
      target.hidden = true;
    }
  }
}

function formatSize(bytes) {
  const megabytes = bytes / 1048576;
  return `${megabytes >= 100 ? Math.round(megabytes) : megabytes.toFixed(1)} MB`;
}

function formatDate(date) {
  return new Intl.DateTimeFormat('en-GB', {day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC'}).format(date);
}

async function onCopyClick(event) {
  const button = event.target instanceof Element ? event.target.closest('[data-copy="sha256"]') : null;
  if (!button || !currentSha) return;
  try {
    await navigator.clipboard.writeText(currentSha);
    button.textContent = 'Copied';
    copyStatus.textContent = 'SHA-256 copied to the clipboard.';
  } catch {
    const code = button.parentElement?.querySelector('code');
    if (code) getSelection()?.selectAllChildren(code);
    button.textContent = 'Press Ctrl+C';
    copyStatus.textContent = 'SHA-256 selected. Press Ctrl+C to copy it.';
  }
  clearTimeout(copyTimers.get(button));
  copyTimers.set(button, setTimeout(() => {
    button.textContent = 'Copy';
  }, 2200));
}

// Haunted focus explainer. Visual only: the slider sets --drain (CSS grayscale/saturate on the
// real pet) and how many ghosts and threads show. The numbers use the documented default rule:
// a full drain takes 90 minutes and Study restores colour at the same rate.
function initHauntedPreview() {
  const scene = document.querySelector('[data-haunt-scene]');
  const input = document.querySelector('[data-energy]');
  if (!scene || !input) return;
  const valueOut = document.querySelector('[data-energy-value]');
  const readout = document.querySelector('[data-energy-readout]');
  const ghosts = [...scene.querySelectorAll('[data-ghost]')];

  const render = () => {
    const energy = clamp(Math.round(Number(input.value)), 0, 100);
    const drain = 1 - energy / 100;
    scene.style.setProperty('--drain', drain.toFixed(3));
    ghosts.forEach((ghost, index) => {
      const presence = clamp(drain * ghosts.length - index, 0, 1);
      ghost.style.display = presence > 0 ? '' : 'none';
      ghost.style.opacity = (presence * (0.5 + 0.45 * drain)).toFixed(3);
    });
    if (valueOut) valueOut.textContent = `${energy}%`;
    if (readout) readout.textContent = describeEnergy(energy);
    input.setAttribute('aria-valuetext', `${energy}% energy`);
  };
  input.addEventListener('input', render);
  render();
}

function describeEnergy(energy) {
  if (energy >= 100) return 'Full colour. Nothing has drained.';
  const minutes = (100 - energy) / 100 * DEFAULT_FULL_DRAIN_MINUTES;
  const span = minutes < 1 ? 'under a minute' : `about ${formatMinutes(minutes)}`;
  return `At the default rate, this much colour drains after ${span} with a distraction open, and comes back after the same time in distraction-free Study.`;
}

function formatMinutes(value) {
  const minutes = Math.round(value);
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return rest ? `${hours} h ${rest} min` : `${hours} h`;
}

// The pets load separately so the rest of the page works even if the renderer cannot.
function loadPets() {
  const hero = document.querySelector('[data-luma-host="hero"]');
  const scene = document.querySelector('[data-haunt-scene]');
  const sad = document.querySelector('[data-luma-host="sad"]');
  if (!hero && !scene && !sad) return;
  import('./pets.js').then(({mountHeroPet, mountHauntedPet, mountSadPet}) => {
    if (hero) mountHeroPet(hero);
    if (scene) mountHauntedPet(scene);
    if (sad) mountSadPet(sad);
  }).catch(() => {
    for (const label of document.querySelectorAll('[data-luma-activity]')) label.textContent = 'Luma could not load.';
  });
}

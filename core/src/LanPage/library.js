'use strict';

const $ = id => document.getElementById(id);
const device = document.body.dataset.device;
// The catalog has results for Steam devices only. Another computer shows none.
const verifies = document.body.dataset.verifies === 'true';
for (const element of document.querySelectorAll('[data-verification]')) element.hidden = !verifies;
const isMac = /^Mac/i.test(navigator.userAgentData?.platform ?? navigator.platform);
$('filter-shortcut').textContent = isMac ? '⌘F' : 'Ctrl+F';
$('filter').setAttribute('aria-keyshortcuts', (isMac ? 'Meta+F' : 'Control+F') + ' /');
const sheet = $('sheet');
const confirmation = $('confirm');
const selected = new Set();
const newFiles = new Set();
const photos = new Map();
const systems = { nes: 'NES', snes: 'SNES', n64: 'Nintendo 64', gb: 'Game Boy', ps1: 'PlayStation', dreamcast: 'Dreamcast', atari7800: 'Atari 7800', atari2600: 'Atari 2600', c64: 'Commodore 64', amiga: 'Amiga', arcade: 'Arcade', megadrive: 'Sega Mega Drive' };
const views = { all: 'All games', favorites: 'Favorites', unverified: 'Unverified', ...systems };
const date = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' });
const sorters = {
  title: (a, b) => a.title.localeCompare(b.title),
  allTimeRank: (a, b) => (a.allTimeRank ?? Infinity) - (b.allTimeRank ?? Infinity),
  year: (a, b) => (a.year ?? Infinity) - (b.year ?? Infinity),
  releases: (a, b) => b.releases - a.releases,
  size: (a, b) => b.sizeBytes - a.sizeBytes,
  added: (a, b) => Date.parse(b.added) - Date.parse(a.added),
};
let token;
let games = [];
let view = 'all';
let libraryRevision = '';
let libraryRequest = 0;
let catalogEnabled = false;
let details;
let detailId;
let detailRequest = 0;
let tab = 'Game info';
let removal;
let uploading = false;
let pendingFiles = [];
let dragDepth = 0;
let toastTimer;

function node(tag, text, classes) {
  const element = document.createElement(tag);
  if (text != null) element.textContent = text;
  if (classes) element.className = classes;
  return element;
}

function button(text, action, classes, label) {
  const element = node('button', text, classes);
  element.type = 'button';
  if (label) element.setAttribute('aria-label', label);
  element.addEventListener('click', action);
  return element;
}

function showConnectionLost(lost) {
  $('pair-connection').hidden = !lost;
  $('library-connection').hidden = !lost;
  $('sheet-connection').hidden = !lost;
  $('connected').textContent = lost ? 'Connection lost' : 'Connected';
}

async function request(path, options = {}) {
  let response;
  try {
    response = await fetch(path, options);
  } catch {
    showConnectionLost(true);
    throw new Error('Could not reach the launcher.');
  }
  showConnectionLost(false);
  return response;
}

async function api(path, options = {}) {
  const session = token;
  const response = await request(path, {
    ...options, headers: { 'X-Upload-Token': session, ...options.headers },
  });
  if (response.status === 403 && token === session) {
    showPairPage('Pair with the launcher again.');
    void requestPairing();
  }
  if (!response.ok) {
    const payload = await response.json().catch(() => null);
    throw new Error(payload?.error || 'The launcher could not complete that request.');
  }
  return response;
}

function write(path, body) {
  return api(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
}

function pairError(message) {
  $('pair-error').textContent = message;
  $('pair-error').hidden = !message;
  $('code').setAttribute('aria-invalid', Boolean(message));
}

function showPairPage(message = '') {
  token = undefined;
  games = [];
  libraryRevision = '';
  catalogEnabled = false;
  selected.clear();
  newFiles.clear();
  pendingFiles = [];
  clearPhotos();
  confirmation.close();
  sheet.close();
  $('tray').hidden = true;
  $('tray').hidePopover?.();
  $('toast').hidden = true;
  $('toast').hidePopover?.();
  hideDragOverlay();
  $('rows').replaceChildren();
  $('app').hidden = true;
  $('pair-page').hidden = false;
  $('pair').reset();
  pairError(message);
  $('code').focus();
}

async function requestPairing() {
  try { await request('/pair/request', { method: 'POST' }); }
  catch { /* The connection banner offers Retry. */ }
}

$('address').textContent = location.origin;
$('code').addEventListener('input', () => pairError(''));
$('pair').addEventListener('submit', async event => {
  event.preventDefault();
  $('connect').disabled = true;
  pairError('');
  try {
    const response = await request('/pair', { method: 'POST', headers: { 'X-Pairing-Code': $('code').value } });
    const reply = await response.json();
    if (!response.ok) {
      pairError(reply.error || 'Could not pair with the launcher.');
      $('code').focus();
      return;
    }
    token = reply.token;
    resetFilters();
    await loadLibrary();
    $('pair-page').hidden = true;
    $('app').hidden = false;
    (games.length ? $('filter') : $('empty').querySelector('button')).focus();
  } catch (error) {
    if (token) showPairPage(error.message);
  } finally {
    $('connect').disabled = false;
  }
});
void requestPairing();

$('disconnect').addEventListener('click', async () => {
  try {
    await api('/disconnect', { method: 'POST' });
    showPairPage();
  } catch (error) {
    if (token) toast(error.message);
  }
});

document.querySelectorAll('[data-retry]').forEach(retry => {
  retry.addEventListener('click', () => {
    if (!token) return void requestPairing();
    void loadLibrary().catch(() => {});
  });
});

async function loadLibrary() {
  const requestNumber = ++libraryRequest;
  const session = token;
  const library = await (await api('/api/library')).json();
  if (requestNumber !== libraryRequest || !token || session !== token) return;
  const revision = JSON.stringify(library);
  if (revision === libraryRevision) return;
  libraryRevision = revision;
  if (catalogEnabled && !library.catalogEnabled) {
    sheet.close();
    clearPhotos();
  }
  catalogEnabled = library.catalogEnabled;
  games = library.games;
  for (const id of selected)
    if (!games.some(game => game.files.includes(id))) selected.delete(id);
  $('host').textContent = device[0].toUpperCase() + device.slice(1) + ' · ' + library.host;
  $('auto-start').checked = library.startAutomatically;
  $('library-note').textContent = games.length === 0 ? 'Your library is empty.' :
    gameCount(games.length) + ' on your ' + device + ', ' +
    formatSize(games.reduce((sum, game) => sum + game.sizeBytes, 0)) + '. Play them on the TV.';
  $('all-count').textContent = games.length;
  $('favorites-count').textContent = games.filter(game => game.favorite).length;
  $('unverified-count').textContent = games.filter(game => !game.verified).length;
  for (const [view, name] of Object.entries(systems))
    $(view + '-count').textContent = games.filter(game => game.systems.includes(name)).length;
  renderRows();
}

setInterval(() => {
  if (token && !uploading && !confirmation.open) void loadLibrary().catch(() => {});
}, 8000);

$('auto-start').addEventListener('change', async () => {
  const control = $('auto-start');
  const enabled = control.checked;
  control.disabled = true;
  try {
    const result = await (await write('/api/start-automatically', { enabled })).json();
    control.checked = result.startAutomatically;
    libraryRevision = '';
  } catch (error) {
    control.checked = !enabled;
    if (token) toast(error.message);
  } finally {
    control.disabled = false;
  }
});

function setMenu(open) {
  $('sidebar').classList.toggle('open', open);
  $('mobile-menu').setAttribute('aria-expanded', open);
}
$('mobile-menu').addEventListener('click', () => setMenu(!$('sidebar').classList.contains('open')));
document.querySelectorAll('[data-view]').forEach(link => link.addEventListener('click', () => {
  resetFilters(link.dataset.view);
  setMenu(false);
  renderRows();
}));
$('clear-filter').addEventListener('click', () => {
  resetFilters();
  renderRows();
  $('filter').focus();
});
function resetFilters(nextView = 'all') {
  view = nextView;
  $('filter').value = '';
  $('system').value = '';
  $('status').value = '';
  $('favorite-only').checked = false;
  selected.clear();
  for (const link of document.querySelectorAll('[data-view]')) {
    if (link.dataset.view === view) link.setAttribute('aria-current', 'page');
    else link.removeAttribute('aria-current');
  }
  $('heading').textContent = $('crumb').textContent = views[view];
}
$('filter').addEventListener('input', renderRows);
for (const id of ['system', 'status', 'favorite-only', 'sort']) $(id).addEventListener('change', renderRows);
$('sort-all-time').addEventListener('click', () => {
  $('sort').value = 'allTimeRank';
  renderRows();
});
$('sort-size').addEventListener('click', () => {
  $('sort').value = 'size';
  renderRows();
});

document.addEventListener('keydown', event => {
  if (event.key === 'Escape') {
    for (const menu of document.querySelectorAll('.row-menu[open]')) menu.open = false;
  }
  if (!token || sheet.open || confirmation.open) return;
  const command = (isMac ? event.metaKey : event.ctrlKey) && event.key.toLowerCase() === 'f';
  const slash = event.key === '/' && !event.target.matches('input, textarea, select, [contenteditable]');
  if ((command || slash) && !$('toolbar').hidden && !$('filter').closest('[hidden]')) {
    event.preventDefault();
    $('filter').focus();
    $('filter').select();
  }
});

function shownGames() {
  const query = $('filter').value.trim().toLowerCase();
  const system = $('system').value || systems[view];
  const status = $('status').value;
  return games.filter(game =>
    game.title.toLowerCase().includes(query) &&
    (!system || game.systems.includes(system)) &&
    (!status || game.verified === (status === 'verified')) &&
    (view !== 'unverified' || !game.verified) &&
    ((!$('favorite-only').checked && view !== 'favorites') || game.favorite)
  ).sort((a, b) => sorters[$('sort').value](a, b) || sorters.title(a, b));
}

function isSelected(game) {
  return game.files.some(id => selected.has(id));
}
function selectedGames() {
  return games.filter(isSelected);
}
function select(game, checked) {
  if (checked) selected.add(game.id);
  else for (const file of game.files) selected.delete(file);
}
$('select-all').addEventListener('change', () => {
  for (const game of shownGames()) select(game, $('select-all').checked);
  renderRows();
});
$('bulk-clear').addEventListener('click', () => {
  selected.clear();
  renderRows();
  $('filter').focus();
});
$('bulk-favorite').addEventListener('click', () => void changeFavorite(selectedGames(), true, true));
$('bulk-remove').addEventListener('click', () => confirmGames(selectedGames()));

function gameCount(count) { return count + (count === 1 ? ' game' : ' games'); }

function formatSize(bytes) {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let unit = 0;
  while (bytes >= 1000 && unit < units.length - 1) {
    bytes /= 1000;
    unit++;
  }
  return Number(bytes.toFixed(1)) + ' ' + units[unit];
}

function renderRows() {
  const shown = shownGames();
  const count = selectedGames().length;
  const sortedByRank = $('sort').value === 'allTimeRank';
  $('all-time-header').setAttribute('aria-sort', sortedByRank ? 'ascending' : 'none');
  $('sort-all-time').lastElementChild.textContent = sortedByRank ? '↑' : '↕';
  const sortedBySize = $('sort').value === 'size';
  $('size-header').setAttribute('aria-sort', sortedBySize ? 'descending' : 'none');
  $('sort-size').lastElementChild.textContent = sortedBySize ? '↓' : '↕';
  $('toolbar').hidden = games.length === 0 || count > 0;
  $('bulk').hidden = count === 0;
  $('selected-count').textContent = count + ' selected';
  $('empty').hidden = games.length !== 0;
  $('no-match').hidden = !games.length || shown.length > 0;
  $('table-panel').hidden = shown.length === 0;
  $('row-count').textContent = shown.length ? 'Showing ' + shown.length + ' of ' + gameCount(games.length) : '';
  const shownSelected = shown.filter(isSelected).length;
  $('select-all').checked = shown.length > 0 && shownSelected === shown.length;
  $('select-all').indeterminate = shownSelected > 0 && shownSelected < shown.length;
  const active = document.activeElement?.dataset?.focusKey;
  const rows = shown.map(gameRow);
  $('rows').replaceChildren(...rows);
  if (active) $('rows').querySelector('[data-focus-key="' + active + '"]')?.focus({ preventScroll: true });
}

function gameRow(game) {
  const row = node('tr', null, 'game-row');
  if (isSelected(game)) row.classList.add('selected');
  if (game.files.some(id => newFiles.has(id))) row.classList.add('added');
  row.addEventListener('click', event => {
    if (!event.target.closest('button, input, details')) void openGame(game);
  });
  const checkbox = node('input');
  checkbox.type = 'checkbox';
  checkbox.checked = isSelected(game);
  checkbox.dataset.focusKey = 'check-' + game.id;
  checkbox.setAttribute('aria-label', 'Select ' + game.title);
  checkbox.addEventListener('change', () => {
    select(game, checkbox.checked);
    renderRows();
  });
  const title = button(game.title, () => void openGame(game), 'plain title-link');
  title.dataset.focusKey = 'title-' + game.id;
  const name = node('div', null, 'title-line');
  const star = favoriteButton(game, false);
  star.dataset.focusKey = 'favorite-' + game.id;
  name.append(star, title);
  const rank = game.allTimeRank == null ? null : '#' + game.allTimeRank;
  if (rank) name.append(node('span', rank, 'rank-chip phone-rank'));
  const status = verifies ? cell(badge(game.verified), 'status-cell') : cell(subtitle(game), 'status-cell phone-meta');
  if (verifies) status.append(node('span', subtitle(game), 'phone-meta'));
  const menu = node('details', null, 'row-menu');
  const more = node('summary', '…', 'icon');
  more.setAttribute('aria-label', 'Actions for ' + game.title);
  menu.addEventListener('toggle', () => {
    if (menu.open)
      for (const other of document.querySelectorAll('.row-menu[open]'))
        if (other !== menu) other.open = false;
  });
  const actions = node('div', null, 'panel menu-items');
  actions.append(
    button('Open', () => { menu.open = false; void openGame(game); }, 'plain'),
    button('Remove from library', () => { menu.open = false; confirmGames([game]); }, 'plain danger-text')
  );
  menu.append(more, actions);
  row.append(cell(checkbox, 'check-cell'), cell(picture(game.thumbnail, '', 'thumbnail'), 'cover-cell'),
    cell(name, 'title-cell'), cell(rank ?? '—', 'meta-cell muted'),
    cell(game.year ?? '—', 'meta-cell'), cell(game.system, 'meta-cell'),
    status, cell(game.releases, 'release-cell'), cell(formatSize(game.sizeBytes), 'size-cell'),
    cell(formatDate(game.added), 'added-cell'), cell(menu, 'menu-cell'));
  return row;
}

function cell(content, classes) {
  const element = node('td', null, classes);
  element.append(content);
  return element;
}
document.addEventListener('click', event => {
  for (const menu of document.querySelectorAll('.row-menu[open]'))
    if (!menu.contains(event.target)) menu.open = false;
});

function badge(verified) {
  return node('span', verified ? '✓ Verified' : 'Unverified', 'badge ' + (verified ? 'verified' : 'unverified'));
}
function subtitle(game) { return game.system + (game.year ? ' · ' + game.year : ''); }
function formatDate(value) { return value ? date.format(new Date(value)) : '—'; }

function picture(path, label, classes = '') {
  const element = node('div', null, 'picture ' + classes);
  if (!path) return element;
  if (!photos.has(path)) {
    photos.set(path, api(path).then(response => response.blob()).then(blob => URL.createObjectURL(blob)).catch(() => null));
  }
  const image = node('img', null, element.className);
  image.alt = label;
  photos.get(path).then(url => {
    if (!url) return;
    image.src = url;
    element.replaceWith(image);
  });
  return element;
}
function clearPhotos() {
  for (const url of photos.values()) void url.then(value => { if (value) URL.revokeObjectURL(value); });
  photos.clear();
}

function favoriteButton(game, full) {
  const symbol = game.favorite ? '★' : '☆';
  const toggle = button(symbol + (full ? ' Favorite' : ''), () => void changeFavorite([game], !game.favorite),
    full ? '' : 'plain icon star', (game.favorite ? 'Unfavorite ' : 'Favorite ') + game.title);
  toggle.setAttribute('aria-pressed', game.favorite);
  return toggle;
}

async function changeFavorite(targets, favorite, bulk = false) {
  try {
    await write('/api/favorite', { games: targets.map(game => game.id), favorite });
    if (bulk) selected.clear();
    libraryRevision = '';
    await loadLibrary();
    if (sheet.open && details) {
      const updated = games.find(game => game.files.includes(details.game.id));
      if (updated) {
        details.game.favorite = updated.favorite;
        renderSheet(details.game);
      }
    }
  } catch (error) {
    if (token) toast(error.message);
  }
}

async function openGame(game, nextTab = 'Game info') {
  const requestNumber = ++detailRequest;
  details = undefined;
  detailId = game.id;
  tab = nextTab;
  renderSheet(game);
  if (!sheet.open) sheet.showModal();
  sheet.scrollTop = 0;
  try {
    const loaded = await (await api('/api/game?id=' + game.id)).json();
    if (requestNumber !== detailRequest || !sheet.open) return;
    details = loaded;
    renderSheet(loaded.game);
  } catch (error) {
    if (requestNumber === detailRequest && sheet.open) {
      const retry = button('Retry', () => void openGame(game, tab));
      $('sheet-body').lastElementChild.replaceWith(node('p', error.message, 'error'), retry);
    }
  }
}
$('close-sheet').addEventListener('click', () => sheet.close());
sheet.addEventListener('click', event => { if (event.target === sheet) sheet.close(); });
sheet.addEventListener('close', () => { details = undefined; detailId = undefined; detailRequest++; });

function renderSheet(game) {
  const hero = node('div', null, 'sheet-hero');
  const meta = node('div');
  const heading = node('h1', game.title);
  heading.id = 'sheet-title';
  const badges = node('div', null, 'sheet-badges');
  if (verifies) badges.append(badge(game.verified));
  if (game.allTimeRank != null)
    badges.append(node('span', '#' + game.allTimeRank + ' of the all-time best', 'rank-chip'));
  meta.append(heading, node('p', subtitle(game), 'muted'), badges);
  hero.append(picture(game.thumbnail, 'Cover for ' + game.title), meta);
  const actions = node('div', null, 'actions');
  actions.append(favoriteButton(game, true),
    button('Remove from library', () => confirmGames([game]), 'danger-text'));
  const body = $('sheet-body');
  body.replaceChildren(hero, actions);
  if (!details) {
    body.append(node('p', 'Loading game details…', 'muted'));
    return;
  }

  const unknown = details.catalogState === 'NotFound';
  if (unknown) tab = 'Releases';
  const names = unknown ? ['Releases'] : ['Game info', 'Releases'];
  const tabs = node('div', null, 'sheet-tabs');
  tabs.setAttribute('role', 'tablist');
  tabs.setAttribute('aria-label', 'Game details');
  body.append(tabs);

  function select(name) {
    tab = name;
    renderSheet(game);
    body.querySelector('[role="tab"][aria-selected="true"]').focus();
  }

  for (const [index, name] of (unknown ? names : [...names, 'Playthrough']).entries()) {
    const active = tab === name;
    const control = button(name === 'Releases' ? 'Releases (' + game.releases + ')' : name,
      () => select(name), 'tab plain');
    control.id = 'sheet-tab-' + index;
    control.disabled = name === 'Playthrough';
    control.tabIndex = active ? 0 : -1;
    control.setAttribute('role', 'tab');
    control.setAttribute('aria-selected', active);
    control.setAttribute('aria-controls', 'sheet-panel-' + index);
    tabs.append(control);

    const panel = node('div');
    panel.id = 'sheet-panel-' + index;
    panel.hidden = !active;
    panel.tabIndex = 0;
    panel.setAttribute('role', 'tabpanel');
    panel.setAttribute('aria-labelledby', control.id);
    if (active) panel.append(name === 'Game info' ? gameInfo(details) : releaseList(details));
    body.append(panel);
  }
  tabs.addEventListener('keydown', event => {
    const index = names.indexOf(tab);
    const next = {
      ArrowLeft: (index + names.length - 1) % names.length,
      ArrowRight: (index + 1) % names.length,
      Home: 0,
      End: names.length - 1,
    }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    select(names[next]);
  });
}

function section(title, ...content) {
  const element = node('section', null, 'sheet-section');
  element.append(node('h3', title), ...content);
  return element;
}
function facts(pairs) {
  const list = node('dl', null, 'facts');
  for (const [label, value] of pairs) if (value != null && value !== '') list.append(node('dt', label), node('dd', value));
  return list;
}

function verdict(result) {
  switch (result?.status) {
    case 'works': return '✓ Works';
    case 'attention': return 'Needs attention';
    case 'does_not_work': return 'Does not work';
    default: return 'Unknown';
  }
}

function gameInfo(game) {
  const content = node('div', null, 'sheet-section');
  const notes = {
    Unavailable: 'Game info unavailable. Try again when your device is online.',
    NotLookedUp: 'Game info is off. You can enable it in Settings on your device.',
  };
  const note = notes[game.catalogState] || (!game.verifiedCopy ? 'This file is unverified.' : '');
  if (note) content.append(node('p', note, 'muted'));
  const gameFacts = facts([['Developer', game.developer], ['Publisher', game.publisher], ['Genre', game.genre], ['Players', game.players]]);
  gameFacts.classList.add('game-facts');
  if (gameFacts.childElementCount) content.append(gameFacts);
  if (verifies) content.append(section('Verification on ' + device, facts([
    ['Status', verdict(game.verification)], ['Reason', game.verification?.reason],
    ['Core version', game.verification?.coreVersion],
    ['Test date', game.verification?.testedAt ? formatDate(game.verification.testedAt) : null],
  ])));
  if (game.about) content.append(section('About', node('p', game.about)));
  if (game.impact || game.significance) {
    const editorial = node('div', null, 'editorial');
    if (game.impact) editorial.append(node('strong', game.impact));
    if (game.significance) editorial.append(node('p', game.significance));
    content.append(section('Why it matters', editorial));
  }
  if (game.pictures.length) {
    const gallery = node('div', null, 'pictures');
    game.pictures.forEach((path, index) => gallery.append(picture(path, game.game.title + ' picture ' + (index + 1))));
    content.append(section('Pictures', gallery));
  }
  return content;
}

function releaseList(details) {
  const list = section('Releases you own');
  if (details.catalogState === 'NotFound')
    list.append(node('p', 'Not in the Arcadary database. It plays, but there is no game info.', 'muted'));
  for (const release of details.releases) {
    const group = node('div', null, 'release panel');
    const heading = node('h3', release.label);
    if (release.isDefault) heading.append(' ', node('span', 'Default', 'badge'));
    group.append(heading);
    if (verifies) group.append(node('p', verdict(release.verification), 'muted hint'));
    for (const file of release.files) {
      const row = node('div', null, 'release-file');
      row.append(node('span', file.name), button('Remove', () => {
        const otherReleases = details.releases.filter(other => other !== release).map(other => other.label);
        const remaining = [];
        if (release.files.length > 1) remaining.push('The other files for ' + release.label + ' stay in your library.');
        if (otherReleases.length === 1) remaining.push('The other release (' + otherReleases[0] + ') stays in your library.');
        if (otherReleases.length > 1) remaining.push('The other releases (' + otherReleases.join(', ') + ') stay in your library.');
        if (!remaining.length) remaining.push('This is the only file. The game will be removed from your library.');
        confirmRemoval('Remove ' + details.game.title + ' · ' + release.label + '?',
          'The file ' + file.name + ' and its saved progress will be deleted from your ' + device + '. ' + remaining.join(' '),
          [file.id]);
      }, 'plain danger-text', 'Remove ' + file.name));
      if (release.files.length > 1 && file.isDefault) row.insertBefore(node('span', 'Default file', 'badge'), row.lastChild);
      group.append(row);
    }
    list.append(group);
  }
  return list;
}

function confirmGames(targets) {
  if (!targets.length) return;
  const title = targets.length === 1 ? targets[0].title : gameCount(targets.length);
  const files = targets.flatMap(game => game.files);
  const fileCount = files.length + (files.length === 1 ? ' file' : ' files');
  const count = targets.length === 1 && targets[0].releases > 1
    ? (targets[0].releases === 2 ? 'Both releases' : targets[0].releases + ' releases') + ' (' + fileCount + ')'
    : (targets.length === 1 ? 'The imported copy' : 'The selected games') + ' (' + fileCount + ')';
  confirmRemoval('Remove ' + title + ' from your library?',
    count + ' and ' + (files.length === 1 ? 'its' : 'their') + ' saved progress will be deleted from your ' + device + '.',
    files);
}

function confirmRemoval(title, copy, files) {
  removal = { files };
  $('confirm-title').textContent = title;
  $('confirm-copy').textContent = copy + " This can't be undone.";
  $('confirm-error').hidden = true;
  confirmation.showModal();
}
$('cancel-remove').addEventListener('click', () => confirmation.close());
confirmation.addEventListener('cancel', event => { if ($('confirm-remove').disabled) event.preventDefault(); });
$('confirm-remove').addEventListener('click', async () => {
  const controls = [$('confirm-remove'), $('cancel-remove')];
  controls.forEach(control => { control.disabled = true; });
  try {
    const previous = details?.game.files ?? (detailId ? [detailId] : []);
    await write('/api/remove', removal);
    confirmation.close();
    await loadLibrary();
    if (sheet.open) {
      const remaining = games.find(game => game.files.some(id => previous.includes(id)));
      if (remaining) void openGame(remaining, tab);
      else sheet.close();
    }
    toast('Removed from library');
  } catch (error) {
    if (confirmation.open) {
      $('confirm-error').textContent = error.message;
      $('confirm-error').hidden = false;
    } else if (token) toast(error.message);
    if (token) void loadLibrary().catch(() => {});
  } finally {
    controls.forEach(control => { control.disabled = false; });
  }
});

function toast(message) {
  const element = $('toast');
  element.textContent = message;
  element.hidden = false;
  if (element.showPopover) {
    element.popover = 'manual';
    element.showPopover();
  }
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => {
    element.hidePopover?.();
    element.hidden = true;
  }, 4800);
}

document.querySelectorAll('[data-add]').forEach(add => add.addEventListener('click', () => $('files').click()));
$('files').addEventListener('change', () => {
  enqueue($('files').files);
  $('files').value = '';
});
$('close-tray').addEventListener('click', () => {
  $('tray').hidePopover?.();
  $('tray').hidden = true;
  $('upload-results').replaceChildren();
});
function carriesFiles(event) { return Array.from(event.dataTransfer?.types ?? []).includes('Files'); }
document.addEventListener('dragenter', event => {
  if (!carriesFiles(event) || !token) return;
  event.preventDefault();
  if (++dragDepth === 1) {
    $('drag-overlay').hidden = false;
    $('drag-overlay').showPopover?.();
  }
});
document.addEventListener('dragover', event => {
  if (!carriesFiles(event)) return;
  event.preventDefault();
  event.dataTransfer.dropEffect = token ? 'copy' : 'none';
});
document.addEventListener('dragleave', event => {
  if (carriesFiles(event) && --dragDepth <= 0) hideDragOverlay();
});
document.addEventListener('drop', event => {
  if (!carriesFiles(event)) return;
  event.preventDefault();
  hideDragOverlay();
  if (token) enqueue(event.dataTransfer.files);
});
function hideDragOverlay() {
  dragDepth = 0;
  $('drag-overlay').hidePopover?.();
  $('drag-overlay').hidden = true;
}

function enqueue(files) {
  if (!token || !files.length) return;
  pendingFiles.push(...files);
  if (!uploading) void uploadFiles();
}

async function uploadFiles() {
  const session = token;
  uploading = true;
  const tray = $('tray');
  const results = $('upload-results');
  const progress = $('upload-progress');
  $('close-tray').disabled = true;
  $('tray-title').textContent = 'Adding games';
  results.replaceChildren();
  tray.hidden = false;
  if (tray.showPopover) {
    tray.popover = 'manual';
    tray.showPopover();
  }
  progress.hidden = false;
  let processed = 0, added = 0, firmwareInstalled = 0;
  while (pendingFiles.length && token === session) {
    progress.max = processed + pendingFiles.length;
    progress.value = processed;
    const file = pendingFiles.shift();
    const row = node('li', file.name);
    const status = node('small', 'Sending…', 'muted');
    row.append(status);
    results.append(row);
    row.scrollIntoView({ block: 'nearest' });
    try {
      const reply = await (await api('/upload?' + new URLSearchParams({ name: file.name }), {
        method: 'POST', headers: { 'Content-Type': 'application/octet-stream' }, body: file,
      })).json();
      status.textContent = reply.result;
      if (reply.firmwareInstalled) firmwareInstalled++;
      if (reply.fileSha1) {
        newFiles.add(reply.fileSha1);
        added++;
      }
    } catch (error) {
      status.textContent = error.message;
      status.className = 'error';
    }
    progress.value = ++processed;
  }
  progress.hidden = true;
  $('close-tray').disabled = false;
  $('tray-title').textContent = 'Files processed';
  if (token === session) {
    const skipped = processed - added - firmwareInstalled;
    if (added) {
      resetFilters();
      $('sort').value = 'added';
    }
    libraryRevision = '';
    try { await loadLibrary(); }
    catch { /* Preserve the per-file results and let the player retry. */ }
    if (token === session) {
      const firmware = firmwareInstalled ? ', ' + firmwareInstalled + ' firmware installed' : '';
      toast(added + ' added' + firmware + ', ' + skipped + ' skipped');
    }
  }
  uploading = false;
  if (pendingFiles.length && token) void uploadFiles();
}

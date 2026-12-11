/* CatClaw Music — Windows UI Redesign Demo (vanilla JS, no dependencies) */
'use strict';

/* ---------------- icons ---------------- */
const ICONS = {
  play: '<path d="M8 5.5v13l11-6.5z"/>',
  pause: '<path d="M8 5.5h3.2v13H8zM12.8 5.5H16v13h-3.2z"/>',
  prev: '<path d="M7 5.5v13M19 5.5v13L9 12z"/>',
  next: '<path d="M17 5.5v13M5 5.5v13L15 12z"/>',
  shuffle: '<path d="M4 7h3l10 10h3M17 17v-3M17 17h-3M4 17h3l2-2M14 9l3-3h3M17 6v3M17 6h-3"/>',
  repeat: '<path d="M5 9a4 4 0 0 1 4-4h9M18 5v4M18 5h-4M19 15a4 4 0 0 1-4 4H6M6 19v-4M6 19h4"/>',
  heart: '<path d="M12 20s-7-4.4-7-9.3A4 4 0 0 1 12 8a4 4 0 0 1 7 2.7C19 15.6 12 20 12 20z"/>',
  search: '<circle cx="11" cy="11" r="6.5"/><path d="M16 16l4 4"/>',
  info: '<circle cx="12" cy="12" r="8.5"/><path d="M12 11v5M12 7.8v.2"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M12 3.5v2.2M12 18.3v2.2M4.9 7.9l1.9 1.1M17.2 15l1.9 1.1M4.9 16.1l1.9-1.1M17.2 9l1.9-1.1"/>',
  lyrics: '<path d="M5 6h10M5 10h10M5 14h6M19 4l-3 9-2 1"/>',
  queue: '<path d="M4 6h10M4 10h10M4 14h7M16 12v7M16 12l3-1.5"/>',
  volume: '<path d="M4 10v4h3l4 3V7L7 10zM15 9.5a4 4 0 0 1 0 5M17.5 7a7 7 0 0 1 0 10"/>',
  music: '<path d="M9 18V6l10-2v12M9 18a2 2 0 1 1-4 0 2 2 0 0 1 4 0zM19 16a2 2 0 1 1-4 0 2 2 0 0 1 4 0z"/>',
  library: '<path d="M4 5v14M8 5v14M12 5v14M16 5l4 14"/>',
  discover: '<circle cx="12" cy="12" r="8.5"/><path d="M14.5 9.5l-1.6 4-4 1.6 1.6-4z"/>',
  playlist: '<path d="M4 6h12M4 10h12M4 14h8M17 8v9M17 8l3-1"/><circle cx="15.5" cy="17" r="1.5"/>',
  stats: '<path d="M4 20V9M9 20V4M14 20v-7M19 20V7"/>',
  download: '<path d="M12 4v10M8 10l4 4 4-4M5 19h14"/>',
  remote: '<circle cx="12" cy="12" r="8.5"/><path d="M3.5 12h17M12 3.5c2.4 2.3 3.7 5.2 3.7 8.5s-1.3 6.2-3.7 8.5c-2.4-2.3-3.7-5.2-3.7-8.5S9.6 5.8 12 3.5z"/>',
  tools: '<path d="M14.5 4.5l2 2L20 3l1 1-3.5 3.5 2 2-2 2-2-2-3 3a3.5 3.5 0 1 1-1-1l3-3-2-2z"/>',
  batch: '<rect x="4" y="4" width="7" height="7" rx="1.5"/><rect x="13" y="4" width="7" height="7" rx="1.5"/><rect x="4" y="13" width="7" height="7" rx="1.5"/><path d="M14 17h6M17 14v6"/>',
  ai: '<path d="M12 3l1.8 4.7L18.5 9l-4.7 1.8L12 15.5l-1.8-4.7L5.5 9l4.7-1.3z"/><path d="M18 15l.9 2.1 2.1.9-2.1.9L18 21l-.9-2.1-2.1-.9 2.1-.9z"/>',
  plugin: '<path d="M9 4v4M15 4v4M6 8h12v4a6 6 0 0 1-12 0zM12 18v3"/>',
  close: '<path d="M6 6l12 12M18 6L6 18"/>',
  more: '<circle cx="6" cy="12" r="1"/><circle cx="12" cy="12" r="1"/><circle cx="18" cy="12" r="1"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  chevron: '<path d="M9 6l6 6-6 6"/>',
  down: '<path d="M6 9l6 6 6-6"/>',
  edit: '<path d="M5 19h3l10-10-3-3L5 16z"/><path d="M13 5l3 3"/>',
  check: '<path d="M5 12.5l4.5 4.5L19 7"/>',
  folder: '<path d="M4 7a2 2 0 0 1 2-2h4l2 2h6a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z"/>',
  clock: '<circle cx="12" cy="12" r="8.5"/><path d="M12 7.5V12l3 2"/>',
  sparkle: '<path d="M12 3l1.6 4.4L18 9l-4.4 1.6L12 15l-1.6-4.4L6 9l4.4-1.6z"/>',
  sort: '<path d="M7 5v14M4 16l3 3 3-3M17 19V5M14 8l3-3 3 3"/>',
  filter: '<path d="M4 5h16l-6 7v6l-4 2v-8z"/>',
  trash: '<path d="M5 7h14M10 7V5h4v2M7 7l1 12h8l1-12"/>',
  link: '<path d="M10 14a4 4 0 0 1 0-6l1-1a4 4 0 0 1 6 6l-1 1M14 10a4 4 0 0 1 0 6l-1 1a4 4 0 0 1-6-6l1-1"/>',
  refresh: '<path d="M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5"/>',
  playCircle: '<circle cx="12" cy="12" r="8.5"/><path d="M10 8.5v7l6-3.5z"/>',
  pauseCircle: '<circle cx="12" cy="12" r="8.5"/><path d="M10 9v6M14 9v6"/>',
  grid: '<rect x="4" y="4" width="7" height="7" rx="1.5"/><rect x="13" y="4" width="7" height="7" rx="1.5"/><rect x="4" y="13" width="7" height="7" rx="1.5"/><rect x="13" y="13" width="7" height="7" rx="1.5"/>',
  list: '<path d="M8 6h12M8 12h12M8 18h12M4 6h.1M4 12h.1M4 18h.1"/>',
  speaker: '<path d="M5 9v6h3l4 3V6L8 9zM15 9a4 4 0 0 1 0 6M17.5 6.5a8 8 0 0 1 0 11"/>',
  keyboard: '<rect x="3" y="6" width="18" height="12" rx="2"/><path d="M7 10h.1M11 10h.1M15 10h.1M7 14h10"/>',
  cloud: '<path d="M7 18a4 4 0 0 1-.6-8 5.5 5.5 0 0 1 10.7 1A3.5 3.5 0 0 1 17 18z"/>',
  shield: '<path d="M12 3l7 3v6c0 4.5-3 7.5-7 9-4-1.5-7-4.5-7-9V6z"/><path d="M9 12l2 2 4-4"/>',
  sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2.5v2M12 19.5v2M4.2 4.2l1.4 1.4M18.4 18.4l1.4 1.4M2.5 12h2M19.5 12h2M4.2 19.8l1.4-1.4M18.4 5.6l1.4-1.4"/>',
  moon: '<path d="M20 14.5A8.5 8.5 0 0 1 9.5 4a8.5 8.5 0 1 0 10.5 10.5z"/>'
};

function icon(name, cls = '') {
  const body = ICONS[name] || ICONS.music;
  return `<span class="icon ${cls}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">${body}</svg></span>`;
}

/* ---------------- sample data ---------------- */
const COVERS = {
  discover: ['c-blue', '发', 'c-teal', '每', 'c-amber', '丑', 'c-rose', '孽', 'c-sky', 'Call'],
  songs: [
    { t: '丑八怪', a: '薛之谦', al: '意外', d: '04:13', f: 'FLAC', c: 'c-amber', ch: '丑' },
    { t: 'Call Me Maybe', a: 'Carly Rae Jepsen', al: 'Curiosity', d: '03:13', f: 'MP3 320', c: 'c-rose', ch: 'C' },
    { t: '孽海记', a: '黄诗扶', al: '孽海记', d: '03:49', f: 'FLAC', c: 'c-teal', ch: '孽' },
    { t: 'Call of Silence', a: '澤野弘之 / R!N/Gemie', al: 'TVアニメ「進撃の巨人」', d: '04:52', f: 'FLAC', c: 'c-slate', ch: 'C' },
    { t: "Can't Take My Eyes Off You", a: '王若琳', al: 'The Things We Do For Love', d: '04:24', f: 'MP3 320', c: 'c-rose', ch: '王' },
    { t: '50 Ways to Say Goodbye', a: 'Train', al: 'California 37', d: '04:08', f: 'FLAC', c: 'c-amber', ch: '50' },
    { t: '7月の翼', a: 'Aimer', al: 'Open α Door', d: '04:36', f: 'FLAC', c: 'c-sky', ch: '7' },
    { t: 'A Little Story', a: 'Valentin', al: 'A Little Story', d: '03:41', f: 'MP3 320', c: 'c-blue', ch: 'A' },
    { t: 'A Thousand Miles', a: 'Josh Vietti', al: 'Modern Pop Violin', d: '04:01', f: 'FLAC', c: 'c-slate', ch: 'A' },
    { t: 'All Time Low', a: 'Kurt Hugo Schneider', al: 'All Time Low', d: '03:28', f: 'MP3 320', c: 'c-blue', ch: 'All' },
    { t: 'Beautiful Lies', a: 'Claudia Cream', al: 'Beautiful Lies', d: '03:56', f: 'FLAC', c: 'c-teal', ch: 'B' },
    { t: 'Beethoven Virus', a: 'Diana Boncheva', al: 'Beethoven Virus', d: '03:12', f: 'FLAC', c: 'c-rose', ch: 'B' }
  ],
  lyrics: [
    { t: '如果世界漆黑 其实我很美', tr: 'If the world were dark, I would still be beautiful' },
    { t: '在爱情里面进退 最多被消费', tr: 'In love, advance or retreat, at most being consumed' },
    { t: '无关痛痒的是非', tr: 'Irrelevant right and wrong' },
    { t: '又怎么不对 无所谓', tr: 'Why would it be wrong? Never mind' },
    { t: '如果像你一样 总有人赞美', tr: 'If like you, someone always praises' },
    { t: '围绕着我的卑微 也许能消退', tr: 'The humbleness around me may fade' },
    { t: '其实我并不在意 有很多机会', tr: "Actually I don't care, there are many chances" },
    { t: '像巨人一样的无畏', tr: 'Fearless like a giant' },
    { t: '放纵我心里的鬼', tr: 'Let the ghost in my heart loose' },
    { t: '可是我不配', tr: "But I don't deserve it" }
  ],
  playlists: [
    { n: '深夜循环 · 华语', d: '42 首 · 2 小时 58 分', c: 'c-blue', ch: '夜' },
    { n: '通勤路上的轻电子', d: '28 首 · 1 小时 46 分', c: 'c-teal', ch: '通' },
    { n: '小提琴与钢琴', d: '35 首 · 2 小时 12 分', c: 'c-amber', ch: '琴' },
    { n: 'ACG 女声收藏', d: '61 首 · 3 小时 40 分', c: 'c-rose', ch: 'A' },
    { n: '写代码时听什么', d: '19 首 · 1 小时 08 分', c: 'c-slate', ch: '码' },
    { n: '雨夜 · 器乐', d: '24 首 · 1 小时 31 分', c: 'c-sky', ch: '雨' }
  ],
  artists: [
    { n: '薛之谦', d: '32 首 · 4 张专辑', c: 'c-amber', ch: '薛' },
    { n: '黄诗扶', d: '18 首 · 3 张专辑', c: 'c-teal', ch: '黄' },
    { n: 'Aimer', d: '26 首 · 5 张专辑', c: 'c-sky', ch: 'A' },
    { n: 'Carly Rae Jepsen', d: '14 首 · 2 张专辑', c: 'c-rose', ch: 'C' },
    { n: '澤野弘之', d: '41 首 · 9 张专辑', c: 'c-slate', ch: '澤' },
    { n: 'Train', d: '12 首 · 3 张专辑', c: 'c-blue', ch: 'T' }
  ],
  albums: [
    { n: '意外', a: '薛之谦', d: '2013 · 10 首', c: 'c-amber', ch: '意' },
    { n: 'Curiosity', a: 'Carly Rae Jepsen', d: '2012 · 6 首', c: 'c-rose', ch: 'C' },
    { n: '孽海记', a: '黄诗扶', d: '2021 · 8 首', c: 'c-teal', ch: '孽' },
    { n: 'Open α Door', a: 'Aimer', d: '2023 · 13 首', c: 'c-sky', ch: 'O' },
    { n: 'California 37', a: 'Train', d: '2012 · 11 首', c: 'c-blue', ch: 'C' },
    { n: 'Modern Pop Violin', a: 'Josh Vietti', d: '2016 · 12 首', c: 'c-slate', ch: 'M' }
  ],
  queue: [
    { t: '丑八怪', a: '薛之谦', al: '意外', d: '04:13', c: 'c-amber', ch: '丑', now: true },
    { t: 'Call Me Maybe', a: 'Carly Rae Jepsen', al: 'Curiosity', d: '03:13', c: 'c-rose', ch: 'C' },
    { t: '孽海记', a: '黄诗凡', al: '孽海记', d: '03:49', c: 'c-teal', ch: '孽' },
    { t: 'Call of Silence', a: '澤野弘之', al: '進撃の巨人', d: '04:52', c: 'c-slate', ch: 'C' },
    { t: 'A Thousand Miles', a: 'Josh Vietti', al: 'Modern Pop Violin', d: '04:01', c: 'c-blue', ch: 'A' },
    { t: '7月の翼', a: 'Aimer', al: 'Open α Door', d: '04:36', c: 'c-sky', ch: '7' }
  ],
  downloads: [
    { t: 'Call of Silence', a: '澤野弘之', st: 'downloading', p: 62, s: '4.8 MB/s · 剩余 12 秒', d: 'FLAC' },
    { t: 'Beautiful Lies', a: 'Claudia Cream', st: 'downloading', p: 18, s: '2.1 MB/s · 剩余 48 秒', d: 'FLAC' },
    { t: 'A Little Story', a: 'Valentin', st: 'done', p: 100, s: '已完成 · 8.4 MB', d: 'MP3 320' },
    { t: '50 Ways to Say Goodbye', a: 'Train', st: 'paused', p: 41, s: '已暂停', d: 'FLAC' },
    { t: 'Beethoven Virus', a: 'Diana Boncheva', st: 'done', p: 100, s: '已完成 · 9.1 MB', d: 'FLAC' }
  ]
};

const cover = (c, ch, size = '', extra = '') =>
  `<div class="cover ${c} ${size}" ${extra}><span>${ch}</span></div>`;

const badge = (text, cls = '') => `<span class="badge ${cls}">${text}</span>`;

const songRow = (s, i, opts = {}) => `
  <tr class="${opts.now ? 'playing' : ''} ${opts.selected ? 'selected' : ''}">
    <td class="num">${opts.now ? '<span class="eq"><i></i><i></i><i></i></span>' : (i + 1)}</td>
    <td>
      <div class="tcell">
        ${cover(s.c, s.ch, 'sm')}
        <div class="meta"><strong>${s.t}</strong><span>${s.a}</span></div>
      </div>
    </td>
    <td>${s.al}</td>
    <td>${s.f || ''}</td>
    <td class="dur">${s.d}</td>
    <td>
      <div class="row-actions">
        <button class="icon-btn" title="喜欢">${icon('heart')}</button>
        <button class="icon-btn" title="更多">${icon('more')}</button>
      </div>
    </td>
  </tr>`;

const songsTable = (list, opts = {}) => `
  <div class="table-wrap">
    <table class="table">
      <thead><tr><th class="num">#</th><th>标题</th><th>专辑</th><th>格式</th><th class="dur">时长</th><th></th></tr></thead>
      <tbody>${list.map((s, i) => songRow(s, i, { now: opts.now && i === 0 })).join('')}</tbody>
    </table>
  </div>`;

/* ---------------- navigation ---------------- */
const NAV = [
  { group: '设计', items: [{ id: 'design', icon: 'sparkle', label: '设计规范' }] },
  { group: '播放', items: [
    { id: 'nowplaying', icon: 'playCircle', label: '正在播放' },
    { id: 'queue', icon: 'queue', label: '播放队列' },
    { id: 'fulllyrics', icon: 'lyrics', label: '全屏歌词' }
  ]},
  { group: '发现', items: [
    { id: 'discover', icon: 'discover', label: '发现' },
    { id: 'search', icon: 'search', label: '全局搜索' },
    { id: 'playlists', icon: 'playlist', label: '歌单' }
  ]},
  { group: '音乐库', items: [
    { id: 'library', icon: 'library', label: '音乐库' },
    { id: 'stats', icon: 'stats', label: '聆听统计' }
  ]},
  { group: '在线与远程', items: [
    { id: 'netease', icon: 'cloud', label: '在线音乐' },
    { id: 'downloads', icon: 'download', label: '下载管理', dot: true },
    { id: 'remote', icon: 'remote', label: '远程源' }
  ]},
  { group: '工具', items: [
    { id: 'tools', icon: 'tools', label: '歌曲工具' },
    { id: 'batch', icon: 'batch', label: '批量处理' },
    { id: 'assistant', icon: 'ai', label: 'AI 助手' },
    { id: 'plugins', icon: 'plugin', label: '插件中心' }
  ]}
];

const state = { page: 'discover', theme: 'light', libraryTab: 'songs', settingsSection: 'appearance', searchQuery: '' };

function renderSidebar() {
  const nav = document.getElementById('sidebar-nav');
  nav.innerHTML = NAV.map(g => `
    <div class="nav-group">
      <div class="nav-label">${g.group}</div>
      ${g.items.map(it => `
        <button class="nav-item ${state.page === it.id ? 'active' : ''}" data-page="${it.id}">
          ${icon(it.icon)}<span>${it.label}</span>${it.dot ? '<span class="badge-dot"></span>' : ''}
        </button>`).join('')}
    </div>`).join('');
  nav.querySelectorAll('[data-page]').forEach(btn => {
    btn.addEventListener('click', () => navigate(btn.dataset.page));
  });
  document.querySelectorAll('.sidebar-footer [data-page]').forEach(btn => {
    btn.classList.toggle('active', btn.dataset.page === state.page);
    btn.onclick = () => navigate(btn.dataset.page);
  });
}

function navigate(page) {
  state.page = page;
  if (location.hash !== '#' + page) history.replaceState(null, '', '#' + page);
  renderSidebar();
  renderPage();
  document.getElementById('page-host').scrollTop = 0;
}

function renderPage() {
  const host = document.getElementById('page-host');
  const page = PAGES[state.page] || PAGES.design;
  host.innerHTML = page.render();
  page.mount && page.mount(host);
}

function toast(msg) {
  const el = document.getElementById('toast');
  el.textContent = msg;
  el.classList.add('show');
  clearTimeout(toast._t);
  toast._t = setTimeout(() => el.classList.remove('show'), 1800);
}

/* ---------------- page header helper ---------------- */
const head = (title, sub, actions = '') => `
  <div class="page-head">
    <div><h1>${title}</h1>${sub ? `<div class="sub">${sub}</div>` : ''}</div>
    <div class="page-actions">${actions}</div>
  </div>`;

/* ============================================================
   Pages
   ============================================================ */
const PAGES = {};

/* ---- Design system ---- */
PAGES.design = {
  render() {
    const colors = [
      ['--accent', '#5B6CFF', '主色 / 强调'],
      ['--teal', '#12B8A6', '辅助色 / 成功'],
      ['--amber', '#F0A43A', '警示 / 推荐'],
      ['--rose', '#EC5F7A', '喜欢 / 错误'],
      ['--text', '#141A26', '主文本'],
      ['--text-2', '#4D5870', '次文本'],
      ['--text-3', '#7C879D', '辅助文本'],
      ['--border', 'rgba(17,24,39,.09)', '描边 / 分隔']
    ];
    return `
      ${head('设计规范', 'Windows 原生桌面语言 · Fluent 材质 + 信息密度优先', `<button class="btn" onclick="toast('Demo 中的设计规范页')">${icon('info')} 设计说明</button>`)}
      <div class="principle-grid section">
        <div class="card principle"><h3>桌面优先</h3><p>左侧导航 + 命令栏 + 数据表格的多栏结构，替代手机式的单列大卡片；信息密度提升约 30%，键盘与鼠标均可操作。</p></div>
        <div class="card principle"><h3>Fluent 材质</h3><p>Mica / Acrylic 半透明底板、8px 栅格、12px 圆角、Segoe UI Variable 字体；浅色为默认，深色跟随系统。</p></div>
        <div class="card principle"><h3>层级清晰</h3><p>标题 25 / 区块 15 / 正文 13.5 / 辅助 11；主操作唯一强调色，其余操作使用中性按钮，减少彩色噪声。</p></div>
      </div>

      <div class="section-title"><h2>颜色令牌</h2><span class="hint">浅色主题 · 深色由 CSS 变量自动切换</span></div>
      <div class="token-grid">
        ${colors.map(([n, v, d]) => `<div class="card token"><div class="swatch-lg" style="background:${v}"></div><strong>${d}</strong><code>${n} · ${v}</code></div>`).join('')}
      </div>

      <div class="section-title" style="margin-top:22px"><h2>字体层级</h2><span class="hint">Segoe UI Variable</span></div>
      <div class="card">
        <div class="type-row"><span class="spec">display / 25</span><span style="font-family:var(--font-display);font-size:25px;font-weight:650">发现音乐</span></div>
        <div class="type-row"><span class="spec">title / 16</span><span style="font-size:16px;font-weight:650">最近播放</span></div>
        <div class="type-row"><span class="spec">body / 13.5</span><span>播放列表、歌曲信息与常规说明文字。</span></div>
        <div class="type-row"><span class="spec">caption / 11</span><span style="font-size:11px;color:var(--text-3)">辅助说明 · 格式 · 时长 · 更新时间</span></div>
      </div>

      <div class="section-title" style="margin-top:22px"><h2>组件示例</h2><span class="hint">按钮 / 标签 / 开关 / 进度</span></div>
      <div class="card card-pad" style="margin:0 8px;display:flex;flex-wrap:wrap;gap:18px;align-items:center">
        <button class="btn primary">${icon('play')} 播放全部</button>
        <button class="btn">${icon('plus')} 新建歌单</button>
        <button class="btn ghost">${icon('more')} 更多操作</button>
        <span class="badge">FLAC</span><span class="badge teal">无损</span><span class="badge amber">推荐</span><span class="badge rose">已喜欢</span>
        <button class="switch on"></button><button class="switch"></button>
        <div style="width:180px"><div class="progress"><i style="width:62%"></i></div></div>
        <span class="chip active">全部</span><span class="chip">歌曲</span><span class="chip">专辑</span>
      </div>`;
  }
};

/* ---- Discover ---- */
PAGES.discover = {
  render() {
    return `
      ${head('发现', '晚上好，慢慢听到睡前', `
        <div class="search-inline">${icon('search')}<input class="input" placeholder="搜索歌曲 / 艺人" /></div>
        <button class="btn">${icon('refresh')} 换一批</button>
        <button class="btn primary">${icon('play')} 播放推荐</button>`)}
      <div class="hero">
        <div class="hero-copy">
          <div class="hero-kicker">${icon('sparkle')} 每日推荐 · 12 月 11 日</div>
          <h2>按你的口味挑的 30 首</h2>
          <p>根据最近的循环与收藏生成，包含华语流行、ACG 与器乐。每天 6:00 更新。</p>
          <div class="hero-actions">
            <button class="btn primary" onclick="toast('播放每日推荐')">${icon('play')} 播放全部</button>
            <button class="btn">${icon('heart')} 收藏歌单</button>
          </div>
        </div>
        <div class="hero-art">${cover('c-blue', '30', 'lg')}</div>
      </div>

      <div class="quick-row section">
        ${[['sparkle','问问 Yuki','按心情挑歌'],['clock','随便听听','随机播放全部'],['stats','最多播放','最近 30 天'],['heart','我的收藏','1,284 首']]
          .map(([ic, t, s]) => `<button class="quick" onclick="toast('${t}')"><span class="qicon">${icon(ic)}</span><span class="qmeta"><strong>${t}</strong><span>${s}</span></span></button>`).join('')}
      </div>

      <div class="section">
        <div class="section-title"><h2>最近播放</h2><span class="hint">查看全部 ›</span></div>
        <div class="grid-cards">
          ${[['c-amber','丑','丑八怪','薛之谦'],['c-rose','C','Call Me Maybe','Carly Rae Jepsen'],['c-teal','孽','孽海记','黄诗扶'],['c-slate','C','Call of Silence','澤野弘之'],['c-sky','7','7月の翼','Aimer'],['c-blue','All','All Time Low','Kurt Hugo Schneider']]
            .map(([c,ch,t,s]) => `<button class="tile"><div class="cover ${c}"><span>${ch}</span></div><strong>${t}</strong><span>${s}</span></button>`).join('')}
        </div>
      </div>

      <div class="section">
        <div class="section-title"><h2>为你推荐</h2><span class="hint">根据收藏生成</span></div>
        <div class="grid-cards">
          ${[['c-blue','夜','深夜循环 · 华语','42 首'],['c-teal','通','通勤轻电子','28 首'],['c-amber','琴','小提琴与钢琴','35 首'],['c-rose','A','ACG 女声','61 首'],['c-slate','码','写代码时听','19 首']]
            .map(([c,ch,t,s]) => `<button class="tile"><div class="cover ${c}"><span>${ch}</span></div><strong>${t}</strong><span>${s}</span></button>`).join('')}
        </div>
      </div>

      <div class="section">
        <div class="card" style="margin:0 8px">
          <div class="card-head"><h2>新歌速递</h2><span class="more">查看全部 ${icon('chevron')}</span></div>
          ${songsTable(SAMPLE_SONGS_TAIL, {})}
        </div>
      </div>`;
  }
};

/* ---- Now Playing ---- */
PAGES.nowplaying = {
  render() {
    const lines = DATA.lyrics;
    return `
      ${head('正在播放', '播放页采用「封面 + 歌词」双栏布局，右侧可切换队列 / 歌曲信息', `
        <button class="btn">${icon('lyrics')} 全屏歌词</button>
        <button class="btn">${icon('more')} 更多</button>`)}
      <div class="np-layout">
        <div class="np-left">
          ${cover('c-amber', '丑', 'np-cover')}
          <div>
            <h2 class="np-title">丑八怪</h2>
            <p class="np-artist">薛之谦 · 意外 · 2013</p>
            <div class="np-meta">${badge('FLAC')}${badge('24bit / 96kHz', 'teal')}${badge('本地', 'ghost')}</div>
          </div>
          <div class="np-toolbar">
            <button class="icon-btn active" title="喜欢">${icon('heart')}</button>
            <button class="icon-btn" title="添加到歌单">${icon('plus')}</button>
            <button class="icon-btn" title="分享">${icon('link')}</button>
            <span class="spacer"></span>
            <button class="icon-btn" title="更多">${icon('more')}</button>
          </div>
          <div class="np-progress">
            <input class="range" type="range" min="0" max="253" value="14" />
            <div class="times"><span>00:14</span><span>04:13</span></div>
          </div>
          <div class="np-transport">
            <button class="icon-btn">${icon('shuffle')}</button>
            <button class="icon-btn">${icon('prev')}</button>
            <button class="play-fab">${icon('play')}</button>
            <button class="icon-btn">${icon('next')}</button>
            <button class="icon-btn">${icon('repeat')}</button>
          </div>
          <div class="card card-pad" style="display:flex;flex-direction:column;gap:8px">
            <div style="display:flex;justify-content:space-between;font-size:12px;color:var(--text-2)"><span>音量</span><span>70%</span></div>
            <div style="display:flex;align-items:center;gap:10px">${icon('volume')}<input class="range" type="range" min="0" max="100" value="70" style="flex:1" /></div>
          </div>
        </div>
        <div>
          <div class="card lyrics-card">
            <div class="lyrics-head">
              <h2>歌词</h2>
              <div style="display:flex;gap:6px">
                <span class="chip active">译</span><span class="chip">音</span>
                <button class="icon-btn" title="调整字号">${icon('settings')}</button>
              </div>
            </div>
            <div class="lyrics">
              ${lines.map((l, i) => `<div class="lyric-line ${i === 3 ? 'active' : ''}">${l.t}<span class="tr">${l.tr}</span></div>`).join('')}
            </div>
          </div>
          <div class="card upnext">
            <div class="card-head"><h2>接下来播放</h2><span class="more">打开队列 ${icon('chevron')}</span></div>
            ${DATA.queue.slice(1, 5).map((q, i) => `
              <div class="rank" style="padding:8px 14px">
                <span class="idx">${i + 1}</span>${cover(q.c, q.ch, 'sm')}
                <div class="rmeta"><strong>${q.t}</strong><span>${q.a}</span></div>
                <span style="margin-left:auto;color:var(--text-3);font-size:11px">${q.d}</span>
              </div>`).join('')}
          </div>
        </div>
      </div>`;
  }
};

/* ---- Queue ---- */
PAGES.queue = {
  render() {
    return `
      ${head('播放队列', '6 首 · 24 分钟 · 队列会在重启后恢复（暂停态）', `
        <button class="btn">${icon('shuffle')} 打乱</button>
        <button class="btn">${icon('refresh')} 清空</button>
        <button class="btn primary">${icon('play')} 从当前播放</button>`)}
      <div class="queue-layout">
        <div class="card queue-list">
          <div class="card-head"><h2>接下来</h2><span class="hint" style="font-size:11px;color:var(--text-3)">拖动可调整顺序</span></div>
          <div class="table-wrap">
            <table class="table">
              <thead><tr><th style="width:28px"></th><th class="num">#</th><th>标题</th><th>专辑</th><th class="dur">时长</th><th></th></tr></thead>
              <tbody>
                ${DATA.queue.map((q, i) => `
                  <tr class="${q.now ? 'playing selected' : ''}">
                    <td><span class="drag">${icon('grid')}</span></td>
                    <td class="num">${q.now ? '<span class="now-badge">播放中</span>' : i + 1}</td>
                    <td><div class="tcell">${cover(q.c, q.ch, 'sm')}<div class="meta"><strong>${q.t}</strong><span>${q.a}</span></div></div></td>
                    <td>${q.al}</td>
                    <td class="dur">${q.d}</td>
                    <td><div class="row-actions"><button class="icon-btn">${icon('trash')}</button></div></td>
                  </tr>`).join('')}
              </tbody>
            </table>
          </div>
        </div>
        <div>
          <div class="card">
            <div class="card-head"><h2>最近播放</h2><span class="more">历史 ${icon('chevron')}</span></div>
            ${DATA.songs.slice(6, 11).map((s, i) => `
              <div class="rank" style="padding:7px 14px">
                <span class="idx">${i + 1}</span>${cover(s.c, s.ch, 'sm')}
                <div class="rmeta"><strong>${s.t}</strong><span>${s.a}</span></div>
              </div>`).join('')}
          </div>
          <div class="card card-pad" style="margin-top:14px">
            <h3 style="margin:0 0 8px;font-size:13px">队列来源</h3>
            <div class="conn-row"><span>每日推荐 · 12 月 11 日</span><span class="badge">30 首</span></div>
            <div class="conn-row" style="margin-top:6px"><span>已播放 12 首</span><span style="color:var(--text-3);font-size:11px">今日</span></div>
          </div>
        </div>
      </div>`;
  }
};

/* ---- Full lyrics ---- */
PAGES.fulllyrics = {
  render() {
    return `
      ${head('全屏歌词', '专注模式 · Esc 退出', `<button class="btn">${icon('settings')} 歌词外观</button>`)}
      <div class="card" style="margin:0 8px;padding:28px 0 40px;background:linear-gradient(180deg, rgba(240,164,58,.14), transparent 40%)">
        <div style="display:flex;align-items:center;gap:14px;justify-content:center;margin-bottom:26px">
          ${cover('c-amber', '丑', 'md')}
          <div><div style="font-size:16px;font-weight:650">丑八怪</div><div style="font-size:12px;color:var(--text-3)">薛之谦 · 意外</div></div>
        </div>
        <div class="lyrics" style="max-width:760px;margin:0 auto;padding:0 24px">
          ${DATA.lyrics.map((l, i) => `<div class="lyric-line ${i === 3 ? 'active' : ''}" style="text-align:center;font-size:${i === 3 ? '22px' : '17px'}">${l.t}</div>`).join('')}
        </div>
      </div>`;
  }
};

/* ---- Search ---- */
PAGES.search = {
  render() {
    return `
      <div class="search-hero">
        <h1>搜索</h1>
        <div class="search-big">${icon('search')}<input id="search-input" placeholder="输入歌曲、专辑、艺人或歌单名称…" value="${state.searchQuery}" /></div>
        <div style="display:flex;gap:8px;margin-top:12px;flex-wrap:wrap">
          <span class="chip active">全部</span><span class="chip">歌曲</span><span class="chip">专辑</span><span class="chip">艺人</span><span class="chip">歌单</span>
          <span class="chip" style="margin-left:auto">${icon('clock')} 搜索历史</span>
        </div>
      </div>
      <div class="result-group">
        <h2>歌曲 <span class="count">3 个结果</span></h2>
        <div class="card">${songsTable(DATA.songs.slice(0, 3))}</div>
      </div>
      <div class="result-group">
        <h2>艺人 <span class="count">2 个结果</span></h2>
        <div class="artist-grid" style="padding:12px 4px">
          ${DATA.artists.slice(0, 4).map(a => `<button class="artist"><div class="cover ${a.c}" style="width:96px;height:96px;border-radius:50%;font-size:32px"><span>${a.ch}</span></div><strong>${a.n}</strong><span>${a.d}</span></button>`).join('')}
        </div>
      </div>
      <div class="result-group">
        <h2>歌单 <span class="count">2 个结果</span></h2>
        <div class="grid-cards" style="padding:0 4px">
          ${DATA.playlists.slice(0, 3).map(p => `<button class="tile"><div class="cover ${p.c}"><span>${p.ch}</span></div><strong>${p.n}</strong><span>${p.d}</span></button>`).join('')}
        </div>
      </div>`;
  },
  mount() {
    const input = document.getElementById('search-input');
    input && input.focus();
    input && input.addEventListener('input', () => { state.searchQuery = input.value; });
  }
};

/* ---- Playlists ---- */
PAGES.playlists = {
  render() {
    return `
      ${head('歌单', '6 个歌单 · 本地与在线', `
        <button class="btn">${icon('download')} 导入歌单</button>
        <button class="btn primary">${icon('plus')} 新建歌单</button>`)}
      <div class="grid-cards" style="grid-template-columns:repeat(auto-fill,minmax(180px,1fr))">
        ${DATA.playlists.map(p => `
          <button class="tile" onclick="navigate('playlist')">
            <div class="cover ${p.c}"><span>${p.ch}</span></div>
            <strong>${p.n}</strong><span>${p.d}</span>
          </button>`).join('')}
      </div>`;
  }
};

PAGES.playlist = {
  render() {
    return `
      <div class="detail-head">
        ${cover('c-blue', '夜', '', 'style="width:168px;height:168px;font-size:52px;border-radius:16px"')}
        <div class="dmeta">
          <span class="badge">歌单</span>
          <h1>深夜循环 · 华语</h1>
          <div class="dsub">42 首 · 2 小时 58 分 · 更新于 12 月 10 日</div>
          <div class="dsub">适合夜里写东西时听，慢慢更新。</div>
          <div class="detail-actions">
            <button class="btn primary">${icon('play')} 播放全部</button>
            <button class="btn">${icon('shuffle')} 随机播放</button>
            <button class="btn ghost">${icon('edit')} 编辑</button>
            <button class="btn ghost">${icon('more')}</button>
          </div>
        </div>
      </div>
      <div class="card" style="margin:0 8px">${songsTable(DATA.songs.slice(0, 8), { now: true })}</div>`;
  }
};

/* ---- Library ---- */
PAGES.library = {
  render() {
    const tab = state.libraryTab;
    let body = '';
    if (tab === 'songs') body = `<div class="card">${songsTable(DATA.songs, { now: true })}</div>`;
    if (tab === 'artists') body = `<div class="card"><div class="artist-grid">${DATA.artists.map(a => `<button class="artist"><div class="cover ${a.c}" style="width:96px;height:96px;border-radius:50%;font-size:32px"><span>${a.ch}</span></div><strong>${a.n}</strong><span>${a.d}</span></button>`).join('')}</div></div>`;
    if (tab === 'albums') body = `<div class="grid-cards" style="padding:12px">${DATA.albums.map(a => `<button class="tile"><div class="cover ${a.c}"><span>${a.ch}</span></div><strong>${a.n}</strong><span>${a.a} · ${a.d}</span></button>`).join('')}</div>`;
    return `
      ${head('音乐库', '12,860 首歌曲 · 1,024 张专辑 · 386 位艺人', `
        <div class="search-inline">${icon('search')}<input class="input" placeholder="在音乐库中搜索" /></div>
        <button class="btn">${icon('filter')} 筛选</button>
        <button class="btn primary">${icon('refresh')} 重新扫描</button>`)}
      <div class="library-layout">
        <div class="card">
          <div class="filter-group">浏览</div>
          <div class="filter-list">
            <button class="filter-item active">${icon('music')} 全部歌曲 <span class="count">12.8k</span></button>
            <button class="filter-item">${icon('clock')} 最近添加 <span class="count">128</span></button>
            <button class="filter-item">${icon('heart')} 我的收藏 <span class="count">1,284</span></button>
            <button class="filter-item">${icon('folder')} 文件夹 <span class="count">36</span></button>
            <button class="filter-item">${icon('download')} 已下载 <span class="count">642</span></button>
          </div>
          <div class="filter-group">格式</div>
          <div class="filter-list">
            <button class="filter-item">${icon('check')} 无损 FLAC <span class="count">4.1k</span></button>
            <button class="filter-item">${icon('check')} MP3 <span class="count">8.7k</span></button>
          </div>
        </div>
        <div>
          <div class="tabs" style="margin-bottom:12px">
            ${['songs:歌曲', 'artists:艺人', 'albums:专辑'].map(x => { const [id, label] = x.split(':'); return `<button class="tab ${tab === id ? 'active' : ''}" data-tab="${id}">${label}</button>`; }).join('')}
            <span style="margin-left:auto;display:flex;align-items:center;gap:4px;padding:0 8px">
              <button class="icon-btn active">${icon('list')}</button><button class="icon-btn">${icon('grid')}</button>
              <button class="icon-btn">${icon('sort')}</button>
            </span>
          </div>
          ${body}
        </div>
      </div>`;
  },
  mount() {
    document.querySelectorAll('[data-tab]').forEach(t => t.addEventListener('click', () => { state.libraryTab = t.dataset.tab; renderPage(); }));
  }
};

/* ---- Song detail ---- */
PAGES.song = {
  render() {
    return `
      ${head('歌曲详情', '编辑标签、歌词与封面；右侧为只读元数据', `
        <button class="btn">${icon('lyrics')} 歌词</button>
        <button class="btn">${icon('folder')} 打开所在文件夹</button>
        <button class="btn primary">${icon('check')} 保存更改</button>`)}
      <div class="detail-head">
        ${cover('c-amber', '丑', '', 'style="width:168px;height:168px;font-size:52px;border-radius:16px"')}
        <div class="dmeta">
          <h1>丑八怪</h1>
          <div class="dsub">薛之谦 · 意外 · 2013 · 04:13</div>
          <div class="np-meta">${badge('FLAC')}${badge('24bit / 96kHz', 'teal')}${badge('本地文件', 'ghost')}</div>
          <div class="detail-actions">
            <button class="btn primary">${icon('play')} 播放</button>
            <button class="btn">${icon('heart')} 喜欢</button>
            <button class="btn">${icon('plus')} 加入歌单</button>
            <button class="btn ghost">${icon('more')}</button>
          </div>
        </div>
      </div>
      <div style="display:grid;grid-template-columns:1.2fr .8fr;gap:14px;padding:0 8px">
        <div class="card">
          <div class="card-head"><h2>标签编辑</h2><span class="more">从文件名识别 ${icon('chevron')}</span></div>
          <div class="editor-grid">
            <div class="field"><label>标题</label><input class="input" value="丑八怪" /></div>
            <div class="field"><label>艺人</label><input class="input" value="薛之谦" /></div>
            <div class="field"><label>专辑</label><input class="input" value="意外" /></div>
            <div class="field"><label>年份</label><input class="input" value="2013" /></div>
            <div class="field"><label>音轨号</label><input class="input" value="3" /></div>
            <div class="field"><label>流派</label><input class="input" value="华语流行" /></div>
            <div class="field span2"><label>注释</label><input class="input" value="" placeholder="可选" /></div>
          </div>
        </div>
        <div>
          <div class="card">
            <div class="card-head"><h2>文件信息</h2></div>
            <div class="meta-grid">
              <div class="meta-item"><label>路径</label><div class="value" style="word-break:break-all">D:\\Music\\薛之谦\\意外\\03 丑八怪.flac</div></div>
              <div class="meta-item"><label>大小</label><div class="value">28.4 MB</div></div>
              <div class="meta-item"><label>码率</label><div class="value">1,411 kbps</div></div>
              <div class="meta-item"><label>采样率</label><div class="value">96 kHz</div></div>
              <div class="meta-item"><label>修改时间</label><div class="value">2026-11-28 21:04</div></div>
              <div class="meta-item"><label>来源</label><div class="value">本地扫描</div></div>
            </div>
          </div>
          <div class="card" style="margin-top:14px">
            <div class="card-head"><h2>封面</h2><span class="more">更换 ${icon('chevron')}</span></div>
            <div style="display:flex;gap:14px;padding:0 16px 16px">${cover('c-amber', '丑', 'lg')}
              <div style="font-size:11.5px;color:var(--text-3);line-height:1.7">嵌入封面 1200×1200<br/>已匹配（网易云）<br/>上次更新 2026-11-28</div>
            </div>
          </div>
        </div>
      </div>`;
  }
};

/* ---- Stats ---- */
PAGES.stats = {
  render() {
    const bars = [42, 68, 51, 88, 60, 74, 95, 58, 71, 84, 66, 92];
    return `
      ${head('聆听统计', '最近 30 天 · 本地播放记录', `<span class="chip active">30 天</span><span class="chip">今年</span><button class="btn">${icon('download')} 导出</button>`)}
      <div class="stat-cards">
        ${[['总播放', '1,284', '+12% 较上月'], ['总时长', '86 小时', '+8 小时'], ['最爱艺人', '薛之谦', '32 次播放'], ['收藏歌曲', '1,284', '本周 +14']]
          .map(([l, v, d]) => `<div class="card stat"><span class="label">${l}</span><span class="value">${v}</span><span class="delta">${d}</span></div>`).join('')}
      </div>
      <div class="chart-row">
        <div class="card">
          <div class="card-head"><h2>每周播放时长</h2><span class="hint" style="font-size:11px;color:var(--text-3)">单位：小时</span></div>
          <div class="bars">
            ${bars.map((h, i) => `<div class="bar"><i style="height:${h}%"></i><span>${i + 1}月</span></div>`).join('')}
          </div>
        </div>
        <div class="card">
          <div class="card-head"><h2>最常听的艺人</h2><span class="more">全部 ${icon('chevron')}</span></div>
          <div class="rank-list">
            ${DATA.artists.slice(0, 6).map((a, i) => `<div class="rank"><span class="idx">${i + 1}</span>${cover(a.c, a.ch, 'sm')}<div class="rmeta"><strong>${a.n}</strong><span>${32 - i * 3} 次播放</span></div><div class="rbar"><i style="width:${90 - i * 12}%"></i></div></div>`).join('')}
          </div>
        </div>
      </div>`;
  }
};

/* ---- Netease / online ---- */
PAGES.netease = {
  render() {
    return `
      ${head('在线音乐', '网易云歌单导入、在线搜索与试听', `
        <div class="search-inline">${icon('search')}<input class="input" placeholder="搜索网易云歌单 / 歌曲" /></div>
        <button class="btn primary">${icon('download')} 导入</button>`)}
      <div class="conn-grid" style="margin-bottom:18px">
        <div class="card conn">
          <div class="conn-top"><span class="qicon">${icon('link')}</span><div><h3>通过链接导入歌单</h3><div class="url">https://music.163.com/playlist?id=…</div></div></div>
          <div class="conn-row"><span>支持歌单 / 专辑 / 单曲链接</span><button class="btn sm primary">解析链接</button></div>
        </div>
        <div class="card conn">
          <div class="conn-top"><span class="qicon">${icon('cloud')}</span><div><h3>账号歌单</h3><div class="url">未登录 · 仅支持公开歌单</div></div></div>
          <div class="conn-row"><span>登录后可导入自己的歌单</span><button class="btn sm">登录</button></div>
        </div>
      </div>
      <div class="section-title"><h2>推荐导入</h2><span class="hint">来自在线歌单</span></div>
      <div class="grid-cards">
        ${DATA.playlists.map(p => `<button class="tile"><div class="cover ${p.c}"><span>${p.ch}</span></div><strong>${p.n}</strong><span>${p.d}</span></button>`).join('')}
      </div>`;
  }
};

/* ---- Downloads ---- */
PAGES.downloads = {
  render() {
    const row = d => `
      <tr>
        <td><div class="tcell">${cover(d.c || 'c-blue', d.t[0], 'sm')}<div class="meta"><strong>${d.t}</strong><span>${d.a}</span></div></div></td>
        <td>${d.d}</td>
        <td style="min-width:170px">
          <div class="progress"><i style="width:${d.p}%"></i></div>
          <div style="font-size:10.5px;color:var(--text-3);margin-top:4px">${d.s}</div>
        </td>
        <td>${d.st === 'done' ? badge('已完成', 'teal') : d.st === 'paused' ? badge('已暂停', 'amber') : badge('下载中')}</td>
        <td><div class="row-actions">
          <button class="icon-btn" title="${d.st === 'paused' ? '继续' : '暂停'}">${icon(d.st === 'paused' ? 'playCircle' : 'pauseCircle')}</button>
          <button class="icon-btn" title="删除">${icon('trash')}</button>
        </div></td>
      </tr>`;
    return `
      ${head('下载管理', '1 个下载中 · 1 个已暂停 · 已完成 642 首', `
        <button class="btn">${icon('pauseCircle')} 全部暂停</button>
        <button class="btn">${icon('trash')} 清理已完成</button>
        <button class="btn primary">${icon('settings')} 下载设置</button>`)}
      <div class="card" style="margin:0 8px">
        <div class="card-head"><h2>下载任务</h2><span class="more">保存位置：D:\\Music\\Downloads</span></div>
        <div class="table-wrap">
          <table class="table">
            <thead><tr><th>标题</th><th>格式</th><th>进度</th><th>状态</th><th></th></tr></thead>
            <tbody>${DATA.downloads.map(row).join('')}</tbody>
          </table>
        </div>
      </div>`;
  }
};

/* ---- Remote ---- */
PAGES.remote = {
  render() {
    const conns = [
      ['WebDAV', 'https://dav.example.com/music', '已连接 · 2,148 首', 'teal', 'link'],
      ['Subsonic', 'https://navidrome.example.com', '已连接 · 986 首', 'teal', 'cloud'],
      ['SMB / NAS', '\\\\NAS\\Music', '未连接', 'ghost', 'folder'],
      ['CatClaw Server', 'http://127.0.0.1:8964', '同步中 · 42%', '', 'remote']
    ];
    return `
      ${head('远程源', 'WebDAV / Subsonic / SMB / CatClaw Server', `
        <button class="btn">${icon('refresh')} 全部检测</button>
        <button class="btn primary">${icon('plus')} 添加远程源</button>`)}
      <div class="conn-grid">
        ${conns.map(([n, u, s, cls, ic]) => `
          <div class="card conn">
            <div class="conn-top"><span class="qicon">${icon(ic)}</span><div><h3>${n}</h3><div class="url">${u}</div></div></div>
            <div class="conn-row"><span>${s}</span><span>${cls === 'ghost' ? badge('离线', 'ghost') : badge('已连接', cls || '')}</span></div>
            <div style="display:flex;gap:6px"><button class="btn sm">测试连接</button><button class="btn sm">立即同步</button><button class="btn sm ghost">${icon('settings')}</button></div>
          </div>`).join('')}
      </div>
      <div class="section-title" style="margin-top:22px"><h2>同步状态</h2><span class="hint">元数据回填与缓存治理</span></div>
      <div class="card" style="margin:0 8px">
        <div class="card-head"><h2>CatClaw Server 同步</h2><span class="more">自动同步：每 30 分钟 ${icon('chevron')}</span></div>
        <div class="card-pad" style="display:flex;flex-direction:column;gap:10px">
          <div class="conn-row"><span>本次进度</span><span>42% · 已处理 1,024 / 2,436</span></div>
          <div class="progress"><i style="width:42%"></i></div>
          <div class="conn-row"><span>上次同步</span><span>今天 23:02 · 新增 128 / 更新 36</span></div>
          <div class="conn-row"><span>缓存占用</span><span>326 MB / 500 MB · 最近访问淘汰</span></div>
        </div>
      </div>`;
  }
};

/* ---- Song tools ---- */
PAGES.tools = {
  render() {
    const tools = [
      ['edit', '标签编辑', '修改标题、艺人、专辑、年份等标签并写回文件'],
      ['lyrics', '歌词匹配', '从 LRCLIB / 插件源匹配歌词并写入'],
      ['grid', '封面匹配', '批量搜索并嵌入专辑封面'],
      ['batch', '批量重命名', '按模板重命名文件与文件夹'],
      ['refresh', '格式转换', 'FLAC / MP3 / M4A 互转（调用插件）'],
      ['shield', '标签检查', '检测缺失字段与编码问题'],
      ['link', '侧车文件', '导出 / 导入 LRC、封面等侧车'],
      ['stats', '音频分析', '查看码率、采样率、响度信息']
    ];
    return `
      ${head('歌曲工具', '单曲级工具；批量操作请使用「批量处理」', `<button class="btn">${icon('keyboard')} 快捷键</button>`)}
      <div class="tool-grid">
        ${tools.map(([ic, t, d]) => `<button class="card tool" onclick="toast('打开：${t}')"><span class="qicon">${icon(ic)}</span><h3>${t}</h3><p>${d}</p></button>`).join('')}
      </div>`;
  }
};

/* ---- Batch ---- */
PAGES.batch = {
  render() {
    return `
      ${head('批量处理', '重命名 / 标签 / 歌词 / 封面 · 支持撤销', `
        <button class="btn">${icon('clock')} 历史记录</button>
        <button class="btn primary">${icon('play')} 开始处理</button>`)}
      <div class="card" style="margin:0 8px 14px">
        <div class="wizard-steps">
          <span class="step done"><span class="idx">${icon('check')}</span>选择文件</span>
          <span class="step-line"></span>
          <span class="step active"><span class="idx">2</span>配置操作</span>
          <span class="step-line"></span>
          <span class="step"><span class="idx">3</span>预览</span>
          <span class="step-line"></span>
          <span class="step"><span class="idx">4</span>执行</span>
        </div>
      </div>
      <div class="batch-layout">
        <div>
          <div class="card">
            <div class="card-head"><h2>待处理文件（128）</h2><span class="more">添加文件 ${icon('plus')}</span></div>
            <div class="table-wrap">
              <table class="table">
                <thead><tr><th style="width:28px"><input type="checkbox" checked /></th><th>原文件名</th><th>将重命名为</th><th>标签</th><th></th></tr></thead>
                <tbody>
                  ${DATA.songs.slice(0, 7).map(s => `
                    <tr>
                      <td><input type="checkbox" checked /></td>
                      <td><div class="tcell">${cover(s.c, s.ch, 'sm')}<div class="meta"><strong>${s.t}</strong><span>${s.a}</span></div></div></td>
                      <td style="color:var(--text-2);font-size:12px">${s.a} - ${s.t}.flac</td>
                      <td>${badge('完整', 'teal')}</td>
                      <td><div class="row-actions"><button class="icon-btn">${icon('trash')}</button></div></td>
                    </tr>`).join('')}
                </tbody>
              </table>
            </div>
          </div>
        </div>
        <div>
          <div class="card">
            <div class="card-head"><h2>操作配置</h2></div>
            <div class="set-group">
              <div class="set-row"><div class="smeta"><strong>重命名模板</strong><span>{艺人} - {标题}</span></div><button class="btn sm">编辑</button></div>
              <div class="set-row"><div class="smeta"><strong>写入标签</strong><span>标题 / 艺人 / 专辑 / 年份</span></div><button class="switch on"></button></div>
              <div class="set-row"><div class="smeta"><strong>嵌入封面</strong><span>优先使用本地同名图片</span></div><button class="switch on"></button></div>
              <div class="set-row"><div class="smeta"><strong>匹配歌词</strong><span>LRCLIB + 插件源</span></div><button class="switch"></button></div>
            </div>
            <div class="card-pad" style="display:flex;gap:8px">
              <button class="btn" style="flex:1">${icon('refresh')} 重置</button>
              <button class="btn primary" style="flex:1" onclick="toast('开始处理 128 个文件')">${icon('play')} 执行</button>
            </div>
          </div>
        </div>
      </div>`;
  }
};

/* ---- Assistant ---- */
PAGES.assistant = {
  render() {
    return `
      ${head('AI 助手', 'Yuki · 支持本地模型 / OpenAI 兼容接口 / 工具调用', `<button class="btn">${icon('settings')} 模型设置</button><button class="btn primary">${icon('plus')} 新对话</button>`)}
      <div class="assistant-layout">
        <div class="card threads">
          <div class="threads-head"><div class="search-inline">${icon('search')}<input class="input" placeholder="搜索对话" style="width:100%" /></div></div>
          <div class="thread-list">
            ${[['今天听什么？', '推荐几首适合深夜的华语歌…', true], ['整理我的歌单', '把收藏里的歌按风格分组…', false], ['歌词翻译', '把这首歌词翻译成英文…', false], ['上周播放统计', '帮我总结上周的收听数据…', false]]
              .map(([t, s, a]) => `<button class="thread ${a ? 'active' : ''}"><strong>${t}</strong><span>${s}</span></button>`).join('')}
          </div>
        </div>
        <div class="card chat">
          <div class="chat-head">
            <span class="agent-dot">Y</span>
            <div><strong>Yuki</strong><span> · 本地模型 · 可调用音乐工具</span></div>
            <span style="margin-left:auto" class="badge teal">已连接</span>
          </div>
          <div class="chat-body">
            <div class="msg"><span class="who">Y</span><div class="bubble">晚上好呀，想听点什么？我可以按心情、场景或你最近的循环来推荐。</div></div>
            <div class="msg user"><div class="bubble">最近有点失眠，推荐几首安静的中文歌</div><span class="who">你</span></div>
            <div class="msg"><span class="who">Y</span><div class="bubble">试试这几首，都是节奏慢、编曲轻的：<br/>· 黄诗扶《孽海记》<br/>· 薛之谦《丑八怪》<br/>· Aimer《7月の翼》<br/>已经放进播放队列了，要现在播放吗？</div></div>
            <div class="msg"><span class="who">Y</span><div class="bubble" style="display:flex;flex-direction:column;gap:8px">已加入队列 · 3 首<div class="progress"><i style="width:100%"></i></div><div class="tools"><span class="chip">${icon('music')} 已调用 add_to_queue</span><span class="chip">${icon('check')} 3 首</span></div></div></div>
          </div>
          <div class="chat-composer">
            <div class="composer-row">
              <button class="icon-btn">${icon('plus')}</button>
              <textarea class="composer" placeholder="问 Yuki 任何关于音乐的问题…（Enter 发送 / Shift+Enter 换行）"></textarea>
              <button class="play-fab" style="width:38px;height:38px" onclick="toast('发送消息（Demo）')">${icon('play')}</button>
            </div>
            <div class="composer-meta">
              <span class="chip">${icon('ai')} 本地模型</span>
              <span class="chip">${icon('tools')} 工具：17 个</span>
              <span style="margin-left:auto">Enter 发送</span>
            </div>
          </div>
        </div>
      </div>`;
  }
};

/* ---- Plugins ---- */
PAGES.plugins = {
  render() {
    const plugins = [
      ['lyrico', '歌词源聚合', 'v1.4.2 · 作者 lyrico', true, 'LRCLIB、QQ 音乐、酷狗歌词源'],
      ['cover-search', '封面搜索', 'v1.2.0 · 作者 catclaw', true, '多源封面匹配与批量嵌入'],
      ['audio-tag', '标签写回', 'v1.0.8 · 作者 catclaw', true, 'FLAC / MP3 / M4A 标签读写'],
      ['js-demo', '示例脚本插件', 'v0.3.1 · 作者 community', false, 'Node.js 脚本宿主示例']
    ];
    return `
      ${head('插件中心', '4 个已安装 · 市场 12 个可用', `
        <button class="btn">${icon('folder')} 打开插件目录</button>
        <button class="btn primary">${icon('download')} 浏览市场</button>`)}
      <div class="card" style="margin:0 8px 18px">
        <div class="card-head"><h2>已安装</h2><span class="more">检查更新 ${icon('chevron')}</span></div>
        ${plugins.map(([id, n, v, on, d]) => `
          <div class="plugin-row">
            <span class="qicon" style="width:36px;height:36px;border-radius:10px;display:grid;place-items:center;background:var(--accent-weak);color:var(--accent-strong)">${icon('plugin')}</span>
            <div class="pmeta"><strong>${n}</strong><span>${v} · ${d}</span></div>
            <button class="btn sm">配置</button>
            <button class="switch ${on ? 'on' : ''}"></button>
          </div>`).join('')}
      </div>
      <div class="section-title"><h2>市场推荐</h2><span class="hint">来自插件市场</span></div>
      <div class="grid-cards">
        ${[['c-blue','wave','可视化','音频频谱可视化插件'],['c-teal','sync','同步增强','更快的远程曲库同步'],['c-amber','lyrics','歌词翻译','自动翻译日文歌词'],['c-rose','tag','标签清理','清理重复与错误标签']]
          .map(([c,ch,t,d]) => `<button class="tile"><div class="cover ${c}"><span>${ch}</span></div><strong>${t}</strong><span>${d}</span></button>`).join('')}
      </div>`;
  }
};

/* ---- Settings ---- */
const SETTINGS_SECTIONS = [
  ['appearance', '外观', 'settings'],
  ['general', '常规', 'keyboard'],
  ['playback', '播放', 'play'],
  ['lyrics', '歌词', 'lyrics'],
  ['desktoplyric', '桌面歌词', 'speaker'],
  ['local', '本地音乐', 'library'],
  ['network', '网络与同步', 'remote'],
  ['ai', 'AI 助手', 'ai'],
  ['plugins', '插件', 'plugin'],
  ['diagnostic', '诊断', 'shield'],
  ['about', '关于', 'info']
];

function settingsPane() {
  const s = state.settingsSection;
  if (s === 'general') {
    return `
      <div class="set-group">
        <h3>语言与区域</h3>
        <div class="set-row"><div class="smeta"><strong>界面语言</strong><span>重启后生效</span></div><div class="control"><select class="select"><option>简体中文</option><option>English</option></select></div></div>
        <div class="set-row"><div class="smeta"><strong>日期格式</strong><span>跟随系统</span></div><div class="control"><select class="select"><option>跟随系统</option><option>yyyy-MM-dd</option></select></div></div>
      </div>
      <div class="set-group">
        <h3>启动与窗口</h3>
        <div class="set-row"><div class="smeta"><strong>启动时恢复播放队列</strong><span>重启后回到上次队列，保持暂停态</span></div><div class="control"><button class="switch on"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>最小化到托盘</strong><span>关闭窗口时隐藏到系统托盘</span></div><div class="control"><button class="switch on"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>默认窗口比例</strong><span>启动时的窗口大小</span></div><div class="control"><div class="seg"><button class="active">21:9</button><button>16:9</button><button>自动</button></div></div></div>
      </div>
      <div class="set-group">
        <h3>键盘快捷键</h3>
        <div class="set-row"><div class="smeta"><strong>播放 / 暂停</strong></div><div class="control"><span class="chip">Space</span></div></div>
        <div class="set-row"><div class="smeta"><strong>全局搜索</strong></div><div class="control"><span class="chip">Ctrl K</span></div></div>
        <div class="set-row"><div class="smeta"><strong>上一首 / 下一首</strong></div><div class="control"><span class="chip">Ctrl ← / →</span></div></div>
      </div>`;
  }
  if (s === 'lyrics') {
    return `
      <div class="set-group">
        <h3>歌词显示</h3>
        <div class="set-row"><div class="smeta"><strong>显示翻译</strong><span>有翻译时在原文下方显示</span></div><div class="control"><button class="switch on"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>显示罗马音 / 音译</strong><span>日文、韩文歌词的罗马音</span></div><div class="control"><button class="switch"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>去掉空行</strong><span>全屏歌词与播放页同时生效</span></div><div class="control"><button class="switch on"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>逐字卡拉 OK</strong><span>按时间逐字填充高亮</span></div><div class="control"><button class="switch on"></button></div></div>
      </div>
      <div class="set-group">
        <h3>歌词来源</h3>
        <div class="set-row"><div class="smeta"><strong>优先来源</strong><span>侧车 LRC → 内嵌 → 在线 → 插件</span></div><div class="control"><select class="select"><option>侧车 LRC 优先</option><option>在线优先</option></select></div></div>
        <div class="set-row"><div class="smeta"><strong>自动匹配</strong><span>扫描时自动为缺失歌词的歌曲匹配</span></div><div class="control"><button class="switch on"></button></div></div>
      </div>
      <div class="set-group">
        <h3>歌词规则</h3>
        <div class="set-row"><div class="smeta"><strong>清理规则</strong><span>去除时间戳、广告、重复行等</span></div><div class="control"><button class="btn sm">编辑规则</button></div></div>
      </div>`;
  }
  if (s === 'ai') {
    return `
      <div class="set-group">
        <h3>模型配置</h3>
        <div class="set-row"><div class="smeta"><strong>当前模型</strong><span>本地模型 · Qwen2.5-7B-Instruct</span></div><div class="control"><button class="btn sm">管理模型</button></div></div>
        <div class="set-row"><div class="smeta"><strong>接口地址</strong><span>OpenAI 兼容 / 本地</span></div><div class="control"><input class="input" value="http://127.0.0.1:1234/v1" style="width:220px" /></div></div>
        <div class="set-row"><div class="smeta"><strong>API Key</strong><span>已保存 32 位 · 不回显</span></div><div class="control"><button class="btn sm">清除</button></div></div>
      </div>
      <div class="set-group">
        <h3>能力</h3>
        <div class="set-row"><div class="smeta"><strong>联网搜索</strong><span>允许 web_search / fetch_web_page 工具</span></div><div class="control"><button class="switch on"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>长期记忆</strong><span>记住你的偏好并注入提示词</span></div><div class="control"><button class="switch on"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>工具调用</strong><span>17 个音乐工具（播放、搜索、歌单等）</span></div><div class="control"><button class="switch on"></button></div></div>
      </div>`;
  }
  if (s === 'desktoplyric') {
    return `
      <div class="set-group">
        <h3>桌面歌词</h3>
        <div class="set-row"><div class="smeta"><strong>启用桌面歌词</strong><span>在桌面上显示浮动歌词窗</span></div><div class="control"><button class="switch on"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>显示模式</strong><span>单行 / 双行</span></div><div class="control"><div class="seg"><button>单行</button><button class="active">双行</button></div></div></div>
        <div class="set-row"><div class="smeta"><strong>字号</strong><span>14 – 32</span></div><div class="control"><input class="range" type="range" min="14" max="32" value="20" style="width:160px" /><span class="chip">20</span></div></div>
        <div class="set-row"><div class="smeta"><strong>正文颜色</strong><span>当前 #F7E3C8</span></div><div class="control"><div class="swatches"><button class="swatch active" style="background:#F7E3C8"></button><button class="swatch" style="background:#8FA3CC"></button><button class="swatch" style="background:#EC5F7A"></button><button class="swatch" style="background:#12B8A6"></button></div></div></div>
        <div class="set-row"><div class="smeta"><strong>背景透明度</strong><span>黑底 alpha</span></div><div class="control"><input class="range" type="range" min="0" max="100" value="30" style="width:160px" /></div></div>
        <div class="set-row"><div class="smeta"><strong>锁定（点击穿透）</strong><span>鼠标可穿透歌词窗操作下层</span></div><div class="control"><button class="switch"></button></div></div>
        <div class="set-row"><div class="smeta"><strong>置顶显示</strong></div><div class="control"><button class="switch on"></button></div></div>
      </div>`;
  }
  if (s === 'local' || s === 'network' || s === 'plugins' || s === 'diagnostic' || s === 'about') {
    const map = {
      local: ['本地音乐', '音乐目录、扫描与曲库统计', [['音乐目录', 'D:\\Music · 12,860 首'], ['自动扫描', '启动时扫描新增文件'], ['文件命名', '优先使用标签信息']]],
      network: ['网络与同步', '远程源、代理与同步策略', [['远程缓存上限', '500 MB · LRU 淘汰'], ['自动同步', '每 30 分钟'], ['代理', '跟随系统']]],
      plugins: ['插件', '插件目录、宿主与市场', [['脚本宿主', 'Node.js 运行时'], ['自动更新', '启动时检查更新'], ['插件目录', 'D:\\CatClaw\\plugins']]],
      diagnostic: ['诊断', '日志、崩溃报告与诊断包', [['日志级别', 'Info'], ['崩溃日志', '最近 200 行'], ['诊断包', '一键导出']]],
      about: ['关于', '版本与开源许可', [['版本', '2.2.3 (Windows)'], ['开源许可', '7 个运行时组件'], ['检查更新', '已是最新']]]
    };
    const [title, desc, rows] = map[s];
    return `<div class="set-group"><h3>${title}</h3><p class="desc">${desc}</p>
      ${rows.map(([k, v]) => `<div class="set-row"><div class="smeta"><strong>${k}</strong><span>${v}</span></div><div class="control"><button class="btn sm">打开</button></div></div>`).join('')}
    </div>`;
  }
  // appearance (default)
  return `
    <div class="set-group">
      <h3>主题</h3>
      <p class="desc">浅色为默认；深色可跟随系统。</p>
      <div class="set-row"><div class="smeta"><strong>外观模式</strong><span>浅色 / 深色 / 跟随系统</span></div>
        <div class="control"><div class="seg"><button class="active">浅色</button><button>深色</button><button>跟随系统</button></div></div></div>
      <div class="set-row"><div class="smeta"><strong>强调色</strong><span>用于选中态、主按钮与进度</span></div>
        <div class="control"><div class="swatches">
          <button class="swatch active" style="background:#5B6CFF"></button>
          <button class="swatch" style="background:#12B8A6"></button>
          <button class="swatch" style="background:#F0A43A"></button>
          <button class="swatch" style="background:#EC5F7A"></button>
          <button class="swatch" style="background:#8B5CF6"></button>
        </div></div></div>
      <div class="set-row"><div class="smeta"><strong>背景材质</strong><span>Mica 桌面底板 + 内容区薄亚克力</span></div>
        <div class="control"><div class="seg"><button class="active">薄亚克力</button><button>Mica</button><button>纯色</button></div></div></div>
    </div>
    <div class="set-group">
      <h3>布局与密度</h3>
      <div class="set-row"><div class="smeta"><strong>界面密度</strong><span>紧凑 / 舒适</span></div><div class="control"><div class="seg"><button class="active">紧凑</button><button>舒适</button></div></div></div>
      <div class="set-row"><div class="smeta"><strong>侧边栏</strong><span>显示标签 / 仅图标</span></div><div class="control"><div class="seg"><button class="active">显示标签</button><button>仅图标</button></div></div></div>
      <div class="set-row"><div class="smeta"><strong>窗口默认比例</strong><span>启动尺寸</span></div><div class="control"><div class="seg"><button class="active">21:9</button><button>16:9</button></div></div></div>
      <div class="set-row"><div class="smeta"><strong>封面圆角</strong><span>与系统 Fluent 圆角一致</span></div><div class="control"><input class="range" type="range" min="0" max="24" value="12" style="width:160px" /></div></div>
    </div>
    <div class="set-group">
      <h3>动画与动效</h3>
      <div class="set-row"><div class="smeta"><strong>页面转场</strong><span>淡入 + 轻微上移</span></div><div class="control"><button class="switch on"></button></div></div>
      <div class="set-row"><div class="smeta"><strong>降低动效</strong><span>尊重系统"减少动画"设置</span></div><div class="control"><button class="switch"></button></div></div>
    </div>`;
}

PAGES.settings = {
  render() {
    return `
      ${head('设置', '所有选项即时保存 · 部分需要重启生效', `<button class="btn">${icon('refresh')} 恢复默认</button>`)}
      <div class="settings-layout">
        <div class="card settings-nav">
          ${SETTINGS_SECTIONS.map(([id, label, ic]) => `<button class="nav-item ${state.settingsSection === id ? 'active' : ''}" data-set="${id}">${icon(ic)}<span>${label}</span></button>`).join('')}
        </div>
        <div class="card settings-pane" id="settings-pane">${settingsPane()}</div>
      </div>`;
  },
  mount() {
    document.querySelectorAll('[data-set]').forEach(b => b.addEventListener('click', () => { state.settingsSection = b.dataset.set; renderPage(); }));
  }
};

/* ---- About ---- */
PAGES.about = {
  render() {
    return `
      ${head('关于与更新', '', `<button class="btn">${icon('link')} 项目主页</button>`)}
      <div class="card" style="margin:0 8px 14px">
        <div class="about-hero">
          <span class="brand-mark"></span>
          <div style="flex:1">
            <h1>CatClaw Music</h1>
            <p>Windows 2.2.3 · .NET 11 · WinUI 3</p>
          </div>
          <div style="text-align:right">
            <div class="badge teal">已是最新版本</div>
            <div style="font-size:11px;color:var(--text-3);margin-top:6px">检查于 今天 23:58</div>
          </div>
        </div>
      </div>
      <div style="display:grid;grid-template-columns:1fr 1fr;gap:14px;padding:0 8px">
        <div class="card">
          <div class="card-head"><h2>更新</h2><span class="more">发布说明 ${icon('chevron')}</span></div>
          <div class="card-pad" style="display:flex;flex-direction:column;gap:10px">
            <div class="conn-row"><span>当前版本</span><span>2.2.3</span></div>
            <div class="conn-row"><span>上次检查</span><span>今天 23:58</span></div>
            <div class="conn-row"><span>更新通道</span><span>稳定版</span></div>
            <button class="btn">${icon('refresh')} 检查更新</button>
          </div>
        </div>
        <div class="card">
          <div class="card-head"><h2>数据与诊断</h2></div>
          <div class="link-list">
            <div class="link-row"><span class="lr-left">${icon('folder')} 打开数据目录</span><a href="#">打开</a></div>
            <div class="link-row"><span class="lr-left">${icon('shield')} 导出诊断包</span><a href="#">导出</a></div>
            <div class="link-row"><span class="lr-left">${icon('link')} 开源许可</span><a href="#">查看</a></div>
            <div class="link-row"><span class="lr-left">${icon('keyboard')} 快捷键</span><a href="#">查看</a></div>
          </div>
        </div>
      </div>`;
  }
};

/* ---------------- boot ---------------- */
const DATA = {
  songs: COVERS.songs,
  queue: COVERS.queue,
  lyrics: COVERS.lyrics,
  playlists: COVERS.playlists,
  artists: COVERS.artists,
  albums: COVERS.albums,
  downloads: COVERS.downloads
};
const SAMPLE_SONGS_TAIL = COVERS.songs.slice(5, 10);

function applyIcons() {
  document.querySelectorAll('[data-icon]').forEach(el => {
    const name = el.dataset.icon;
    el.innerHTML = icon(name);
    el.classList.add('icon');
  });
}

function initTheme() {
  const btn = document.getElementById('theme-toggle');
  const set = t => {
    state.theme = t;
    document.body.dataset.theme = t;
    btn.innerHTML = icon(t === 'light' ? 'moon' : 'sun');
    btn.title = t === 'light' ? '切换深色' : '切换浅色';
  };
  set('light');
  btn.addEventListener('click', () => set(state.theme === 'light' ? 'dark' : 'light'));
}

function initSearch() {
  const input = document.getElementById('global-search');
  input.addEventListener('keydown', e => {
    if (e.key === 'Enter') {
      state.searchQuery = input.value;
      navigate('search');
    }
  });
  document.addEventListener('keydown', e => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      input.focus();
      input.select();
    }
  });
}

function initPlayer() {
  const btn = document.getElementById('demo-play');
  let playing = false;
  btn.addEventListener('click', () => {
    playing = !playing;
    btn.innerHTML = icon(playing ? 'pause' : 'play');
  });
}

document.addEventListener('DOMContentLoaded', () => {
  applyIcons();
  initTheme();
  initSearch();
  initPlayer();
  const initial = (location.hash || '').replace('#', '');
  if (initial && PAGES[initial]) state.page = initial;
  window.addEventListener('hashchange', () => {
    const id = location.hash.replace('#', '');
    if (id && PAGES[id] && id !== state.page) navigate(id);
  });
  renderSidebar();
  renderPage();
});

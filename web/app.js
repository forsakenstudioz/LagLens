'use strict';
(() => {
  // ================================================================ bridge to the C# side
  const hasBridge = !!(window.chrome && window.chrome.webview);
  const pending = new Map();
  const liveSubs = new Set();
  let nextId = 1;
  let lastLive = null;

  function api(m, p = {}) {
    return new Promise((resolve, reject) => {
      if (!hasBridge) { reject(new Error('LagLens is not connected.')); return; }
      const id = nextId++;
      pending.set(id, { resolve, reject });
      window.chrome.webview.postMessage(JSON.stringify({ id, m, p }));
    });
  }

  if (hasBridge) {
    window.chrome.webview.addEventListener('message', ev => {
      const d = ev.data;
      if (!d) return;
      if (d.push === 'live') {
        lastLive = d;
        for (const f of liveSubs) { try { f(d); } catch (e) { console.error(e); } }
        updateNavFoot();
        return;
      }
      if (d.push === 'nav') { go(d.page); return; }
      const p = pending.get(d.id);
      if (!p) return;
      pending.delete(d.id);
      if (d.ok) p.resolve(d.r); else p.reject(new Error(d.e || 'Request failed'));
    });
  }

  // ================================================================ tiny DOM helpers
  const $ = s => document.querySelector(s);

  function h(tag, props, ...kids) {
    const el = document.createElement(tag);
    if (props) {
      for (const [k, v] of Object.entries(props)) {
        if (v == null || v === false) continue;
        if (k === 'class') el.className = v;
        else if (k === 'style') el.style.cssText = v;
        else if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
        else if (k === 'hidden') el.hidden = true;
        else el.setAttribute(k, v === true ? '' : v);
      }
    }
    for (const kid of kids.flat(Infinity)) {
      if (kid == null || kid === false) continue;
      el.append(kid instanceof Node ? kid : document.createTextNode(String(kid)));
    }
    return el;
  }

  function clear(el) { while (el.firstChild) el.removeChild(el.firstChild); return el; }

  const ICON = {
    now: '<path d="M2 12h4l3-8 4 16 3-8h6"/>',
    game: '<rect x="2" y="7" width="20" height="11" rx="5"/><path d="M7 10.5v5M4.5 13h5"/><circle cx="16" cy="11.5" r="1" fill="currentColor"/><circle cx="18.5" cy="14.5" r="1" fill="currentColor"/>',
    history: '<path d="M3 3v18h18"/><path d="M7 15l4-5 3 3 5-6"/>',
    apps: '<rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/>',
    report: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/><path d="M12 11l1 2.2 2.2 1-2.2 1L12 17.4l-1-2.2-2.2-1 2.2-1z"/>',
    settings: '<path d="M4 6h9M17 6h3M4 12h3M11 12h9M4 18h11M19 18h1"/><circle cx="15" cy="6" r="2"/><circle cx="9" cy="12" r="2"/><circle cx="17" cy="18" r="2"/>',
    good: '<circle cx="12" cy="12" r="9"/><path d="M8 12.5l2.6 2.6L16.2 9.5"/>',
    warn: '<path d="M12 3.6L2.6 20h18.8z"/><path d="M12 10v4.2M12 17.2v.3"/>',
    serious: '<circle cx="12" cy="12" r="9"/><path d="M12 7.5v5.5M12 16.4v.3"/>',
    critical: '<circle cx="12" cy="12" r="9"/><path d="M9 9l6 6M15 9l-6 6"/>',
    na: '<circle cx="12" cy="12" r="9"/><path d="M8 12h8"/>',
    info: '<circle cx="12" cy="12" r="9"/><path d="M12 11v5.4M12 7.6v.3"/>',
    server: '<rect x="3" y="4" width="18" height="7" rx="2"/><rect x="3" y="13" width="18" height="7" rx="2"/><path d="M7 7.5h.01M7 16.5h.01"/>',
    globe: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3z"/>',
    router: '<rect x="3" y="13" width="18" height="7" rx="2"/><path d="M7 16.5h.01M11 16.5h.01M17 13V8M14.5 5.5a3.5 3.5 0 0 1 5 0"/>',
    wifi: '<path d="M2 8.5a15 15 0 0 1 20 0M5 12a10 10 0 0 1 14 0M8.5 15.5a5 5 0 0 1 7 0M12 19h.01"/>',
    cable: '<rect x="6" y="3" width="12" height="9" rx="1.5"/><path d="M9 3v3M12 3v3M15 3v3M12 12v9"/>',
    shield: '<path d="M12 3l8 3v6c0 4.5-3.4 8-8 9-4.6-1-8-4.5-8-9V6z"/><path d="M8.5 12l2.5 2.5 4.5-5"/>',
    download: '<path d="M12 4v11M7 10l5 5 5-5M5 20h14"/>',
    copy: '<rect x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2"/>',
    folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
    external: '<path d="M14 4h6v6M20 4l-9 9M18 14v4a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4"/>',
    refresh: '<path d="M20 11a8 8 0 1 0-2.3 5.7M20 4v7h-7"/>',
    route: '<circle cx="6" cy="18" r="2.5"/><circle cx="18" cy="6" r="2.5"/><path d="M8.5 18H15a3 3 0 0 0 0-6H9a3 3 0 0 1 0-6h6.5"/>',
    table: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 10h18M3 15h18M10 4v16"/>',
    back: '<path d="M15 5l-7 7 7 7"/>',
    exit: '<path d="M10 4H6a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h4M15 16l4-4-4-4M19 12H9"/>',
    cpu: '<rect x="6" y="6" width="12" height="12" rx="2"/><rect x="9.5" y="9.5" width="5" height="5" rx="1"/><path d="M9 2v4M15 2v4M9 18v4M15 18v4M2 9h4M2 15h4M18 9h4M18 15h4"/>',
    input: '<rect x="2" y="7" width="13" height="10" rx="2"/><path d="M5 10.5h.01M8.5 10.5h.01M12 10.5h.01M6 14h5"/><rect x="17.5" y="7" width="5" height="10" rx="2.5"/><path d="M20 9.5v1.5"/>',
    phone: '<rect x="7" y="2" width="10" height="20" rx="2.5"/><path d="M11 18h2"/>',
  };

  function icon(name) {
    const t = document.createElement('template');
    t.innerHTML = `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICON[name] || ''}</svg>`;
    return t.content.firstElementChild;
  }

  const MARK = {
    loss: '<svg class="mk" viewBox="0 0 12 12" aria-hidden="true"><rect x="5" y="1" width="2.2" height="10" fill="#dc3c3d"/></svg>',
    freeze: '<svg class="mk" viewBox="0 0 12 12" aria-hidden="true"><path d="M1 2h10L6 10.5z" fill="#f18a59"/></svg>',
    hitch: '<svg class="mk" viewBox="0 0 12 12" aria-hidden="true"><path d="M6 1l5 5-5 5-5-5z" fill="#fbb315"/></svg>',
    offline: '<svg class="mk" viewBox="0 0 12 12" aria-hidden="true"><rect width="12" height="12" rx="2" fill="rgba(220,60,61,0.45)"/></svg>',
    stutter: '<svg class="mk" viewBox="0 0 12 12" aria-hidden="true"><rect x="2" y="2" width="8" height="8" fill="#fbb315"/></svg>',
  };
  function mark(name) {
    const t = document.createElement('template');
    t.innerHTML = MARK[name];
    return t.content.firstElementChild;
  }

  // ================================================================ formatting
  const C = {
    game: '#338ced', inet: '#e76624', router: '#00a888', down: '#9887ef', up: '#e24d8b',
    good: '#0aac23', warn: '#fbb315', serious: '#f18a59', critical: '#dc3c3d',
    grid: '#262b37', ink2: '#9aa1b1', surface: '#151821',
  };
  const GRADE = ['Excellent', 'Good', 'Okay', 'Poor', 'Very bad'];
  const statusOf = g => g == null || g < 0 || g === 5 ? 'na' : g <= 1 ? 'good' : g === 2 ? 'warn' : g === 3 ? 'serious' : 'critical';
  const isNum = v => typeof v === 'number' && isFinite(v);

  const fmtMs = v => !isNum(v) ? '–' : v < 1 ? '<1 ms' : v < 10 ? `${(+v.toFixed(1))} ms` : `${Math.round(v)} ms`;
  const fmtPct = v => !isNum(v) ? '–' : v <= 0 ? '0%' : v < 0.1 ? '<0.1%' : v < 10 ? `${+v.toFixed(1)}%` : `${Math.round(v)}%`;
  function fmtBytes(b) {
    if (!isNum(b)) return '–';
    if (b >= 1e9) return `${+(b / 1e9).toFixed(2)} GB`;
    if (b >= 1e6) return `${+(b / 1e6).toFixed(b >= 1e8 ? 0 : 1)} MB`;
    if (b >= 1e3) return `${Math.round(b / 1e3)} KB`;
    return `${Math.round(b)} B`;
  }
  function fmtRate(bps) {
    if (!isNum(bps)) return '–';
    const b = bps * 8;
    if (b >= 1e9) return `${+(b / 1e9).toFixed(2)} Gbps`;
    if (b >= 1e6) return `${+(b / 1e6).toFixed(b >= 1e8 ? 0 : 1)} Mbps`;
    if (b >= 1e3) return `${Math.round(b / 1e3)} kbps`;
    return `${Math.round(b)} bps`;
  }
  const fmtAxisRate = v => {
    const b = v * 8;
    if (b >= 1e9) return `${+(b / 1e9).toFixed(1)}G`;
    if (b >= 1e6) return `${+(b / 1e6).toFixed(b >= 1e7 ? 0 : 1)}M`;
    if (b >= 1e3) return `${Math.round(b / 1e3)}k`;
    return `${Math.round(b)}`;
  };
  const ep = (ip, port) => (String(ip).includes(':') ? `[${ip}]:${port}` : `${ip}:${port}`);
  const axisMs = v => v === 0 ? '0' : `${v} ms`;
  const fmtPps = v => !isNum(v) ? '–' : `${Math.round(v)}/s`;
  function fmtDur(s) {
    if (!isNum(s)) return '–';
    s = Math.max(0, Math.round(s));
    if (s < 60) return `${s} s`;
    if (s < 3600) return s >= 600 || s % 60 === 0 ? `${Math.floor(s / 60)} min` : `${Math.floor(s / 60)} min ${s % 60} s`;
    const hh = Math.floor(s / 3600), mm = Math.floor((s % 3600) / 60);
    return mm ? `${hh} h ${mm} min` : `${hh} h`;
  }
  const tf = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit' });
  const tfs = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  const dtf = new Intl.DateTimeFormat(undefined, { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
  const fTime = t => tf.format(new Date(t * 1000));
  const fTimeS = t => tfs.format(new Date(t * 1000));
  const fDateTime = t => dtf.format(new Date(t * 1000));
  function ago(t) {
    const s = Date.now() / 1000 - t;
    if (s < 60) return 'just now';
    if (s < 3600) return `${Math.floor(s / 60)} min ago`;
    if (s < 86400 && new Date(t * 1000).getDate() === new Date().getDate()) return `today ${fTime(t)}`;
    return fDateTime(t);
  }

  function chip(grade, text) {
    const st = statusOf(grade);
    return h('span', { class: `chip ${st}` }, icon(grade === 5 ? 'info' : st), text ?? (grade === 5 ? 'Info' : grade == null || grade < 0 ? 'No data' : GRADE[grade]));
  }

  function card(title, sub, ...actions) {
    const body = h('div');
    const el = h('section', { class: 'card' },
      h('div', { class: 'card-head' },
        h('div', {}, h('h3', {}, title), sub ? h('div', { class: 'sub' }, sub) : null),
        actions.length ? h('div', { class: 'row-actions' }, actions) : null),
      body);
    return { el, body };
  }

  function table(cols, rows, opt = {}) {
    const thead = h('thead', {}, h('tr', {}, cols.map(c => h('th', { class: c.r ? 'r' : '' }, c.label))));
    const tbody = h('tbody');
    for (const row of rows) {
      const tr = h('tr', { class: opt.onclick ? 'click' : '' }, cols.map(c => h('td', { class: c.r ? 'r' : '' }, c.get(row))));
      if (opt.onclick) tr.addEventListener('click', () => opt.onclick(row, tr));
      tbody.append(tr);
    }
    return h('div', { class: 'table-wrap' }, h('table', { class: 't' }, thead, tbody));
  }

  function toast(msg, err) {
    const t = $('#toast');
    t.textContent = msg;
    t.className = 'toast' + (err ? ' err' : '');
    t.hidden = false;
    clearTimeout(toast.timer);
    toast.timer = setTimeout(() => { t.hidden = true; }, err ? 7000 : 3500);
  }
  const showError = e => toast(e && e.message ? e.message : String(e), true);
  window.addEventListener('error', e => showError(e.error || e.message));
  window.addEventListener('unhandledrejection', e => showError(e.reason));

  // ================================================================ tooltip
  const tip = () => $('#tooltip');
  function placeTip(x, y) {
    const t = tip();
    t.hidden = false;
    const w = t.offsetWidth, hh = t.offsetHeight;
    let left = x + 16, top = y + 16;
    if (left + w > innerWidth - 8) left = x - w - 16;
    if (top + hh > innerHeight - 8) top = y - hh - 16;
    t.style.left = `${Math.max(8, left)}px`;
    t.style.top = `${Math.max(8, top)}px`;
  }
  const hideTip = () => { tip().hidden = true; };

  // ================================================================ time charts (uPlot)
  function niceMax(max, floor) {
    const m = Math.max((isNum(max) ? max : 0) * 1.12, floor);
    const p = 10 ** Math.floor(Math.log10(m));
    const n = m / p;
    const steps = [1, 1.2, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10];
    return steps.find(x => n <= x + 1e-9) * p;
  }

  const TIME_INCRS = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400, 172800, 604800];
  const dayFmt = new Intl.DateTimeFormat(undefined, { weekday: 'short', day: 'numeric', month: 'short' });
  function axisTime(v, incr) {
    const d = new Date(v * 1000);
    if (incr >= 86400) return dayFmt.format(d);
    const t = incr < 60 ? tfs.format(d) : tf.format(d);
    // show the day under the first tick of each new day
    if (incr >= 3600 && d.getHours() < incr / 3600) return `${t}\n${dayFmt.format(d)}`;
    return t;
  }

  const hexA = (hex, a) => {
    const n = parseInt(hex.slice(1), 16);
    return `rgba(${n >> 16},${(n >> 8) & 255},${n & 255},${a})`;
  };

  class TimeChart {
    constructor(host, cfg) {
      this.cfg = Object.assign({ height: 220, markers: {}, yFmt: v => String(v), axisFmt: null, floor: 10, zoom: false, maxPoints: 0, refs: null, yMax: null, guide: null, legend: true }, cfg);
      this.legendEl = h('div', { class: 'legend', hidden: !this.cfg.legend });
      this.guideEl = this.cfg.guide ? h('div', { class: 'guide' }, icon('info'), h('span', {}, this.cfg.guide)) : null;
      this.plotEl = h('div', { class: 'plot' });
      this.tableEl = h('div', { class: 'table-wrap', hidden: true });
      this.hintEl = this.cfg.zoom ? h('div', { class: 'hint' }, 'Drag across the chart to zoom in, double-click to zoom out.') : null;
      this.root = h('div', { class: 'chart' }, this.guideEl, this.legendEl, this.plotEl, this.hintEl, this.tableEl);
      host.append(this.root);
      this.hidden = new Set();
      this.raw = null;
      this.u = null;
      this.buildLegend();
      this.ro = new ResizeObserver(() => this.resize());
      this.ro.observe(this.plotEl);
    }

    refs() {
      const r = this.cfg.refs;
      if (!r) return [];
      return (typeof r === 'function' ? r(this.raw) : r) || [];
    }

    setGuide(text) {
      if (this.guideEl) this.guideEl.lastChild.textContent = text;
    }

    buildLegend() {
      clear(this.legendEl);
      this.cfg.series.forEach((s, i) => {
        const b = h('button', { type: 'button', title: 'Show or hide this line' },
          h('span', { class: 'key', style: `background:${s.color}` }), s.label);
        b.addEventListener('click', () => {
          if (this.hidden.has(i)) this.hidden.delete(i); else this.hidden.add(i);
          b.classList.toggle('off', this.hidden.has(i));
          if (this.u) this.u.setSeries(i + 1, { show: !this.hidden.has(i) });
        });
        this.legendEl.append(b);
      });
      const m = this.cfg.markers;
      const item = (k, text) => this.legendEl.append(h('span', { style: 'display:inline-flex;align-items:center;gap:6px' }, mark(k), text));
      if (this.cfg.series.some(s => s.loss)) item('loss', 'Lost ping');
      if (m.freeze) item('freeze', 'Game freeze');
      if (m.hitch) item('hitch', 'PC hitch');
      if (m.offline) item('offline', 'No internet');
      if (m.stutter) item('stutter', 'Frame stutter');
    }

    setData(raw) {
      this.raw = raw;
      const xs = raw && raw.t ? raw.t : [];
      if (!xs.length) {
        if (this.u) { this.u.destroy(); this.u = null; }
        clear(this.plotEl).append(h('div', { class: 'empty' }, this.cfg.empty || 'No data for this period yet.'));
        return;
      }
      const data = [xs, ...this.cfg.series.map(s => raw[s.key] || xs.map(() => null))];
      if (!this.u) this.create(data); else this.u.setData(data);
      if (!this.tableEl.hidden) this.renderTable();
    }

    push(point, max) {
      if (!this.raw || !this.raw.t) return;
      const r = this.raw;
      for (const k of Object.keys(r)) {
        if (!Array.isArray(r[k])) continue;
        r[k].push(k in point ? point[k] : null);
      }
      const extra = r.t.length - max;
      if (extra > 0) for (const k of Object.keys(r)) if (Array.isArray(r[k])) r[k].splice(0, extra);
      this.setData(r);
    }

    create(data) {
      clear(this.plotEl);
      const self = this;
      const width = Math.max(320, this.plotEl.clientWidth || 640);
      const opts = {
        width,
        height: this.cfg.height,
        padding: [12, 10, 0, 0],
        legend: { show: false },
        cursor: {
          y: false,
          points: { size: 9, width: 2, stroke: C.surface, fill: (u, i) => { const st = u.series[i].stroke; return typeof st === 'function' ? st(u, i) : st; } },
          drag: { x: this.cfg.zoom, y: false, setScale: this.cfg.zoom },
        },
        scales: {
          x: { time: true },
          y: {
            range: (u, min, max) => {
              if (self.cfg.yMax != null) return [0, self.cfg.yMax];
              const refs = self.refs();
              const top = refs.length ? Math.max(isNum(max) ? max : 0, ...refs.map(r => r.value)) : max;
              return [0, niceMax(top, self.cfg.floor)];
            },
          },
        },
        axes: [
          {
            stroke: C.ink2, grid: { stroke: C.grid, width: 1 }, ticks: { stroke: C.grid, width: 1, size: 4 }, font: '12px "Segoe UI"', space: 78,
            incrs: TIME_INCRS, values: (u, splits, ax, space, incr) => splits.map(v => axisTime(v, incr)),
          },
          {
            stroke: C.ink2, grid: { stroke: C.grid, width: 1 }, ticks: { show: false }, font: '12px "Segoe UI"', size: 62,
            values: (u, vals) => vals.map(v => (self.cfg.axisFmt || self.cfg.yFmt)(v)),
          },
        ],
        series: [{}, ...this.cfg.series.map((s, i) => ({
          label: s.label, stroke: s.color, width: 2, spanGaps: false, show: !this.hidden.has(i),
          points: { show: false }, fill: s.fill ? hexA(s.color, 0.1) : undefined,
        }))],
        hooks: {
          draw: [u => self.drawMarks(u)],
          setCursor: [u => self.onCursor(u)],
        },
      };
      this.u = new uPlot(opts, data, this.plotEl);
      this.u.over.addEventListener('mouseleave', hideTip);
    }

    resize() {
      if (!this.u) return;
      const w = this.plotEl.clientWidth;
      if (w > 0 && Math.abs(w - this.u.width) > 2) this.u.setSize({ width: w, height: this.cfg.height });
    }

    drawMarks(u) {
      const raw = this.raw, m = this.cfg.markers;
      if (!raw || !raw.t) return;
      const ctx = u.ctx, { left, top, width, height } = u.bbox, dpr = window.devicePixelRatio || 1, xs = raw.t;
      const bucket = raw.bucket || 1;
      ctx.save();
      ctx.beginPath();
      ctx.rect(left, top, width, height);
      ctx.clip();
      if (m.offline && raw.off) {
        ctx.fillStyle = 'rgba(220,60,61,0.16)';
        for (let i = 0; i < xs.length; i++) {
          if (!raw.off[i]) continue;
          let j = i;
          while (j + 1 < xs.length && raw.off[j + 1]) j++;
          const x0 = u.valToPos(xs[i], 'x', true), x1 = u.valToPos(xs[j] + bucket, 'x', true);
          ctx.fillRect(x0, top, Math.max(2 * dpr, x1 - x0), height);
          i = j;
        }
      }
      const lossKeys = this.cfg.series.filter((s, i) => s.loss && !this.hidden.has(i)).map(s => s.loss);
      if (lossKeys.length) {
        ctx.fillStyle = C.critical;
        const w = Math.max(2, Math.round(2 * dpr)), hh = 9 * dpr;
        for (let i = 0; i < xs.length; i++) {
          let lost = 0;
          for (const k of lossKeys) lost += (raw[k] && raw[k][i]) || 0;
          if (!lost) continue;
          const x = u.valToPos(xs[i], 'x', true);
          ctx.fillRect(Math.round(x - w / 2), top + height - hh, w, hh);
        }
      }
      const tri = (x, color, diamond) => {
        ctx.fillStyle = color;
        ctx.beginPath();
        if (diamond) {
          const y = top + 15 * dpr, r = 5 * dpr;
          ctx.moveTo(x, y - r); ctx.lineTo(x + r, y); ctx.lineTo(x, y + r); ctx.lineTo(x - r, y);
        } else {
          ctx.moveTo(x - 5 * dpr, top + 1); ctx.lineTo(x + 5 * dpr, top + 1); ctx.lineTo(x, top + 9 * dpr);
        }
        ctx.closePath();
        ctx.fill();
      };
      let prevY = -1e9;
      for (const ref of this.refs().slice().sort((a, b) => b.value - a.value)) {
        const y = Math.round(u.valToPos(ref.value, 'y', true)) + 0.5;
        if (y < top || y > top + height) continue;
        ctx.strokeStyle = 'rgba(154,161,177,0.8)';
        ctx.lineWidth = 1.5 * dpr;
        ctx.setLineDash([6 * dpr, 4 * dpr]);
        ctx.beginPath(); ctx.moveTo(left, y); ctx.lineTo(left + width, y); ctx.stroke();
        ctx.setLineDash([]);
        ctx.font = `${11 * dpr}px "Segoe UI"`;
        ctx.fillStyle = '#b5bccb';
        ctx.textAlign = 'right';
        const below = y - top < 16 * dpr || y - prevY < 18 * dpr;
        prevY = y;
        ctx.textBaseline = below ? 'top' : 'bottom';
        const tx = left + width - 6 * dpr, ty = below ? y + 3 * dpr : y - 3 * dpr;
        const tw = ctx.measureText(ref.label).width, th = 15 * dpr;
        ctx.fillStyle = 'rgba(21,24,33,0.82)';   // halo in the card colour, so the label stays readable over the data
        ctx.fillRect(tx - tw - 5 * dpr, below ? ty - 2 * dpr : ty - th + 2 * dpr, tw + 10 * dpr, th);
        ctx.fillStyle = '#b5bccb';
        ctx.fillText(ref.label, tx, ty);
      }
      if (m.freeze && raw.st) for (let i = 0; i < xs.length; i++) if (raw.st[i]) tri(u.valToPos(xs[i], 'x', true), C.serious, false);
      if (m.hitch && raw.hi) for (let i = 0; i < xs.length; i++) if (raw.hi[i]) tri(u.valToPos(xs[i], 'x', true), C.warn, true);
      if (m.stutter && raw.stut) {
        ctx.fillStyle = C.warn;
        for (let i = 0; i < xs.length; i++) if (raw.stut[i]) ctx.fillRect(Math.round(u.valToPos(xs[i], 'x', true) - 3 * dpr), top + 2 * dpr, 6 * dpr, 6 * dpr);
      }
      ctx.restore();
    }

    onCursor(u) {
      const i = u.cursor.idx;
      if (i == null || u.cursor.left == null || u.cursor.left < 0 || !this.raw) { hideTip(); return; }
      const raw = this.raw, t = raw.t[i], b = raw.bucket || 1;
      const el = clear(tip());
      el.append(h('div', { class: 't' }, b >= 60 ? `${fDateTime(t)}${b > 60 ? ` (${fmtDur(b)} average)` : ''}` : b > 1 ? `${fTimeS(t)} (${b} s average)` : fTimeS(t)));
      this.cfg.series.forEach((s, k) => {
        if (this.hidden.has(k)) return;
        const arr = raw[s.key];
        const v = arr ? arr[i] : null;
        const g = v != null && s.grade ? s.grade(v) : -1;
        el.append(h('div', { class: 'row' }, h('i', { class: 'key', style: `background:${s.color}` }), h('b', {}, v == null ? '–' : this.cfg.yFmt(v)),
          h('span', {}, s.label), g >= 0 ? h('span', { class: `tg ${statusOf(g)}` }, GRADE[g]) : null));
      });
      const notes = [];
      for (const s of this.cfg.series) {
        if (!s.loss || !raw[s.loss] || !raw[s.loss][i]) continue;
        notes.push(['loss', `${raw[s.loss][i]} lost ping${raw[s.loss][i] > 1 ? 's' : ''} (${s.label.replace(/ \(.*\)$/, '').toLowerCase()})`]);
      }
      if (this.cfg.markers.freeze && raw.st && raw.st[i]) notes.push(['freeze', `${raw.st[i]} game freeze${raw.st[i] > 1 ? 's' : ''}`]);
      if (this.cfg.markers.hitch && raw.hi && raw.hi[i]) notes.push(['hitch', `${raw.hi[i]} PC hitch${raw.hi[i] > 1 ? 'es' : ''}`]);
      if (this.cfg.markers.offline && raw.off && raw.off[i]) notes.push(['offline', 'No internet']);
      if (this.cfg.markers.stutter && raw.stut && raw.stut[i]) notes.push(['stutter', `${raw.stut[i]} frame stutter${raw.stut[i] > 1 ? 's' : ''}`]);
      for (const [k, text] of notes) el.append(h('div', { class: 'note' }, mark(k), text));
      const r = u.over.getBoundingClientRect();
      placeTip(r.left + u.cursor.left, r.top + (u.cursor.top ?? 0));
    }

    toggleTable(btn) {
      this.tableEl.hidden = !this.tableEl.hidden;
      if (btn) btn.classList.toggle('on', !this.tableEl.hidden);
      if (!this.tableEl.hidden) this.renderTable();
    }

    renderTable() {
      const raw = this.raw;
      clear(this.tableEl);
      if (!raw || !raw.t || !raw.t.length) return;
      const n = raw.t.length, per = Math.max(1, Math.ceil(n / 60));
      const rows = [];
      for (let i = 0; i < n; i += per) {
        const end = Math.min(n, i + per);
        const row = { t: raw.t[i], vals: [], loss: 0, st: 0, hi: 0, off: 0 };
        for (const s of this.cfg.series) {
          let sum = 0, cnt = 0;
          const arr = raw[s.key] || [];
          for (let k = i; k < end; k++) if (isNum(arr[k])) { sum += arr[k]; cnt++; }
          row.vals.push(cnt ? sum / cnt : null);
          if (s.loss && raw[s.loss]) for (let k = i; k < end; k++) row.loss += raw[s.loss][k] || 0;
        }
        for (let k = i; k < end; k++) {
          if (raw.st) row.st += raw.st[k] || 0;
          if (raw.hi) row.hi += raw.hi[k] || 0;
          if (raw.off) row.off += raw.off[k] ? 1 : 0;
        }
        rows.push(row);
      }
      const span = (raw.bucket || 1) * per;
      const cols = [{ label: span >= 60 ? 'From' : 'Time', get: r => span >= 3600 ? fDateTime(r.t) : span >= 60 ? fTime(r.t) : fTimeS(r.t) }];
      this.cfg.series.forEach((s, k) => cols.push({ label: `${s.label} (avg)`, r: true, get: r => r.vals[k] == null ? '–' : this.cfg.yFmt(r.vals[k]) }));
      if (this.cfg.series.some(s => s.loss)) cols.push({ label: 'Lost pings', r: true, get: r => r.loss || '' });
      if (this.cfg.markers.freeze) cols.push({ label: 'Game freezes', r: true, get: r => r.st || '' });
      if (this.cfg.markers.hitch) cols.push({ label: 'PC hitches', r: true, get: r => r.hi || '' });
      if (this.cfg.markers.offline) cols.push({ label: 'Offline', r: true, get: r => r.off ? 'yes' : '' });
      this.tableEl.append(table(cols, rows));
    }

    destroy() {
      this.ro.disconnect();
      if (this.u) this.u.destroy();
      hideTip();
    }
  }

  function tableButton(getChart) {
    const b = h('button', { class: 'btn small ghost', type: 'button', title: 'Show these numbers as a table' }, icon('table'), 'Table');
    b.addEventListener('click', () => getChart().toggleTable(b));
    return b;
  }

  // ================================================================ navigation
  const NAV = [
    ['overview', 'Now', 'now'],
    ['pc', 'PC', 'cpu'],
    ['input', 'Keyboard and mouse', 'input'],
    ['sessions', 'Game sessions', 'game'],
    ['history', 'History', 'history'],
    ['apps', 'Apps', 'apps'],
    ['report', 'AI report', 'report'],
    ['settings', 'Settings', 'settings'],
  ];
  const app = { init: null, page: '', cleanup: [] };

  function buildNav() {
    const nav = $('#nav');
    clear(nav);
    for (const [id, label, ic] of NAV) {
      const b = h('button', { type: 'button', 'data-page': id }, icon(ic), h('span', {}, label));
      if (id === 'overview') b.append(h('span', { class: 'live-dot', id: 'navDot' }));
      b.addEventListener('click', () => go(id));
      nav.append(b);
    }
  }

  function updateNavFoot() {
    const foot = $('#navFoot');
    if (!foot || !app.init) return;
    const d = lastLive;
    const dot = $('#navDot');
    if (dot && d) dot.style.background = d.status.online ? ({ good: C.good, warn: C.warn, serious: C.serious, critical: C.critical, na: '#6e7586' })[statusOf(d.status.grade)] : C.critical;
    const etw = d ? d.etw : app.init.etw;
    const full = etw === 'on';
    const u = d && d.usage;
    const modeName = { light: 'Light', standard: 'Standard', detailed: 'Detailed' }[(d && d.mode) || (app.init.settings && app.init.settings.mode)] || '';
    clear(foot).append(
      h('div', { class: 'mode' }, h('span', { style: `width:8px;height:8px;border-radius:50%;background:${full ? C.good : C.warn}` }), full ? 'Full access' : 'Limited access'),
      modeName ? h('div', {}, `${modeName} mode`) : null,
      u && isNum(u.ram) ? h('div', { class: 'usage', title: 'Memory used by LagLens (like Task Manager shows it). The window is freed when you close it.' },
        h('span', {}, 'Recorder: ', h('b', {}, `${Math.round(u.ram)} MB`), isNum(u.cpu) ? ` · ${u.cpu.toFixed(1)}% CPU` : ''),
        isNum(u.dash) ? h('span', {}, 'This window: ', h('b', {}, `+${Math.round(u.dash)} MB`)) : null) : null,
      h('div', {}, `LagLens ${app.init.version}`));
  }

  function go(page, arg) {
    if (!pages[page]) page = 'overview';
    for (const f of app.cleanup.splice(0)) { try { f(); } catch { /* ignore */ } }
    hideTip();
    app.page = page;
    for (const b of document.querySelectorAll('#nav button')) b.classList.toggle('active', b.dataset.page === page);
    if (location.hash !== `#${page}`) history.replaceState(null, '', `#${page}`);
    const main = clear($('#main'));
    main.scrollTop = 0;
    const root = h('div', { class: 'page' });
    main.append(root);
    Promise.resolve(pages[page](root, arg)).catch(showError);
  }

  const onCleanup = f => app.cleanup.push(f);

  function pageHead(title, sub, ...right) {
    return h('div', { class: 'page-head' }, h('div', {}, h('h1', {}, title), sub ? h('div', { class: 'sub' }, sub) : null), right.length ? h('div', { class: 'row-actions' }, right) : null);
  }

  // ================================================================ shared pieces
  function pcMini(a) {
    if (a.pcOverall == null || a.pcOverall < 0) return null;
    return h('div', { style: 'text-align:right;display:grid;gap:6px;justify-items:end' },
      h('div', { class: 'small muted' }, 'Your PC'), chip(a.pcOverall), h('div', { class: 'small', style: 'max-width:220px' }, a.pcHeadline));
  }

  function verdictBanner(a, extra) {
    const st = statusOf(a.overall);
    extra = extra || pcMini(a);
    return h('section', { class: `card hero ${st}`, style: 'grid-template-columns:auto 1fr auto' },
      h('div', { class: 'orb' }, icon(st)),
      h('div', {}, h('h1', { style: 'font-size:19px' }, a.headline), h('p', { class: 'reason' }, a.reason),
        a.approx ? h('p', { class: 'small faint', style: 'margin-top:6px' }, 'Long period: numbers come from one-minute summaries, so the "95%" values are approximate.') : null),
      extra || h('span'));
  }

  function findingsList(findings) {
    return h('div', { class: 'findings' }, findings.map(f => h('div', { class: `finding s${f.sev}` },
      h('div', { class: 'ic' }, icon(f.sev === 2 ? 'critical' : f.sev === 1 ? 'warn' : f.title === 'Nothing is broken' ? 'good' : 'info')),
      h('div', {},
        h('div', { class: 'ti' }, f.title),
        h('div', { class: 'de' }, f.detail),
        f.fix ? h('div', { class: 'fx' }, h('b', {}, 'What to do: '), f.fix) : null,
        f.evidence ? h('div', { class: 'ev' }, f.evidence) : null))));
  }

  function metricsTable(metrics) {
    return table([
      { label: 'What', get: m => h('span', { title: m.explain }, m.title) },
      { label: 'Yours', get: m => h('b', {}, m.text) },
      { label: 'Should be', get: m => m.should },
      { label: 'Verdict', get: m => chip(m.grade) },
      { label: 'Notes', get: m => h('span', { class: 'muted' }, m.sub || '') },
    ], metrics);
  }

  function tileGrid() {
    const el = h('div', { class: 'tiles' });
    const items = new Map();
    const open = new Set();
    function update(metrics) {
      const keys = new Set();
      for (const m of metrics || []) {
        keys.add(m.key);
        let it = items.get(m.key);
        if (!it) {
          it = {
            label: h('span', { class: 'label' }), chipBox: h('span'), value: h('div', { class: 'value' }),
            should: h('div', { class: 'should' }), sub: h('div', { class: 'sub' }), explain: h('div', { class: 'explain', hidden: true }),
          };
          it.el = h('button', { type: 'button', class: 'tile', title: 'What does this mean?' },
            it.label, h('div', { class: 'row2' }, it.value, it.chipBox), it.should, it.sub, it.explain);
          it.el.addEventListener('click', () => {
            if (open.has(m.key)) open.delete(m.key); else open.add(m.key);
            it.explain.hidden = !open.has(m.key);
          });
          items.set(m.key, it);
          el.append(it.el);
        }
        it.label.textContent = m.title;
        if (it.grade !== m.grade) { it.grade = m.grade; clear(it.chipBox).append(chip(m.grade)); }
        it.value.textContent = m.text;
        it.should.textContent = m.grade === 5 ? m.should : `Should be ${m.should}`;
        it.sub.textContent = m.sub || '';
        it.explain.textContent = m.explain;
        it.explain.hidden = !open.has(m.key);
      }
      for (const [k, it] of items) if (!keys.has(k)) { it.el.remove(); items.delete(k); }
      // keep the server order of metrics
      for (const m of metrics || []) el.append(items.get(m.key).el);
    }
    return { el, update };
  }

  function hopsTable(hops) {
    if (!hops || !hops.length) return h('p', { class: 'muted' }, 'No route measured yet.');
    return h('div', {},
      table([
        { label: 'Hop', get: x => String(x.ttl) },
        { label: 'Address', get: x => x.recv ? (x.ip || '*') : '* (no reply)' },
        { label: 'Name', get: x => h('span', { class: 'muted' }, x.host || '') },
        { label: 'Loss', r: true, get: x => fmtPct(x.loss) },
        { label: 'Average', r: true, get: x => fmtMs(x.avg) },
        { label: 'Best', r: true, get: x => fmtMs(x.best) },
        { label: 'Worst', r: true, get: x => fmtMs(x.worst) },
      ], hops),
      h('p', { class: 'small faint', style: 'margin-top:8px' },
        'Routers often answer these probes slowly or not at all. Loss or delay at one middle hop that does not continue to the later hops is normal. Only problems that carry on to the last hops matter.'));
  }

  const lower = (v, t) => v <= t[0] ? 0 : v <= t[1] ? 1 : v <= t[2] ? 2 : v <= t[3] ? 3 : 4;
  const higher = (v, t) => v >= t[0] ? 0 : v >= t[1] ? 1 : v >= t[2] ? 2 : v >= t[3] ? 3 : 4;
  const pingSeries = () => [
    { key: 'game', label: 'Game server', color: C.game, loss: 'lm', grade: v => lower(v, [30, 60, 90, 140]) },
    { key: 'inet', label: 'Internet (1.1.1.1 / 8.8.8.8)', color: C.inet, loss: 'li', grade: v => lower(v, [20, 40, 70, 120]) },
    { key: 'gw', label: 'Router', color: C.router, loss: 'lg' },
  ];
  const hasData = (raw, key) => !!(raw && raw[key] && raw[key].some(v => v != null));
  const pingRefs = raw => {
    const r = [{ value: 40, label: 'Internet is good below 40 ms' }];
    if (hasData(raw, 'game')) r.push({ value: 60, label: 'Game server is good below 60 ms' });
    return r;
  };
  const PING_GUIDE = 'Lower is better. Dashed lines show the "good" limits. A router spike that doesn\'t also show on the orange internet line is just your router answering pings slowly: harmless.';
  const TRAFFIC_GUIDE = 'Not good or bad by itself: this is how much your PC downloads and uploads. Big downloads while you play can raise your ping.';
  const trafficSeries = () => [
    { key: 'rx', label: 'Download', color: C.down, fill: true },
    { key: 'tx', label: 'Upload', color: C.up, fill: true },
  ];

  // ================================================================ page: Now
  function pageOverview(root) {
    const heroEl = h('section', { class: 'card hero na' });
    const limited = h('div');
    const gameEl = h('section', { class: 'card', hidden: true });
    const tiles = tileGrid();
    const pingCard = card('Ping, last 5 minutes', 'Every second: your router, the internet, and the game server while you play', tableButton(() => pingChart));
    const nowRow = h('div', { class: 'nowrow' });
    pingCard.body.append(nowRow);
    const pingChart = new TimeChart(pingCard.body, {
      series: pingSeries(), markers: { freeze: true, hitch: true, offline: true }, yFmt: fmtMs, axisFmt: axisMs, floor: 20, height: 240,
      empty: 'Collecting the first measurements…', refs: pingRefs, guide: PING_GUIDE,
    });
    const trafficCard = card('Traffic on this PC', 'Everything this PC downloads and uploads, all apps together', tableButton(() => trafficChart));
    const trafficChart = new TimeChart(trafficCard.body, { series: trafficSeries(), yFmt: fmtRate, axisFmt: fmtAxisRate, floor: 125000, height: 160, guide: TRAFFIC_GUIDE });
    const pcEl = h('div');
    const causeEl = h('div');
    const dnsCard = card('DNS servers', 'Every server this connection uses, checked every 30 seconds (last 10 minutes)');
    const appsCard = card('Apps using the internet now', 'Average of the last 5 seconds');
    const eventsCard = card('Recent events', 'Internet drops and network changes in the last 24 hours',
      h('button', { class: 'btn small ghost', type: 'button', onclick: () => go('history') }, 'History'));
    root.append(heroEl, limited, gameEl,
      h('div', { class: 'section-title' }, h('h2', {}, 'Right now (last 2 minutes)')),
      tiles.el, dnsCard.el, causeEl, pcEl, pingCard.el, trafficCard.el, h('div', { class: 'grid cols-2' }, appsCard.el, eventsCard.el));

    let raw = null;
    api('live.series', { seconds: 300 }).then(s => {
      raw = s;
      pingChart.setData(raw);
      trafficChart.raw = raw;
      trafficChart.setData(raw);
    }).catch(showError);

    const loadEvents = () => api('events', { range: '24h', limit: 8 }).then(list => {
      clear(eventsCard.body);
      if (!list.length) { eventsCard.body.append(h('p', { class: 'muted' }, 'Nothing happened: no drops or network changes in the last 24 hours.')); return; }
      eventsCard.body.append(table([
        { label: 'When', get: e => h('span', { class: 'nowrap' }, ago(e.ts)) },
        { label: 'What', get: e => h('div', {}, h('b', {}, e.title), h('div', { class: 'muted small' }, e.detail)) },
      ], list));
    }).catch(() => { });
    loadEvents();
    const evTimer = setInterval(loadEvents, 30000);
    onCleanup(() => clearInterval(evTimer));

    let routeOpen = false;
    const onLive = d => {
      renderHero(heroEl, d, raw);
      renderLimited(limited, d);
      renderGame(gameEl, d, routeOpen, v => { routeOpen = v; renderGame(gameEl, d, routeOpen, null); });
      tiles.update(d.metrics);
      renderDns(dnsCard.body, d);
      if (d.pc && d.pc.refresh) screenHz = d.pc.refresh;
      clear(pcEl).append(pcStripCard(d));
      clear(causeEl);
      if (d.game && d.cause) causeEl.append(causeCard(d.cause, 'What is causing lag right now?'));
      clear(nowRow);
      for (const [k, label, color] of [['gamePing', 'Game server', C.game], ['inetPing', 'Internet', C.inet], ['routerPing', 'Router', C.router]]) {
        const m = (d.metrics || []).find(x => x.key === k);
        if (!m) continue;
        nowRow.append(h('span', { class: 'it', title: m.explain }, h('i', { class: 'key', style: `background:${color}` }), `${label} `, h('b', {}, m.text), chip(m.grade)));
      }
      if (raw && raw.t && d.p && (!raw.t.length || d.p.t > raw.t[raw.t.length - 1])) {
        pingChart.push(d.p, 300);
        trafficChart.setData(raw);
      }
      clear(appsCard.body);
      if (!d.apps || !d.apps.length) appsCard.body.append(h('p', { class: 'muted' }, d.etw === 'on' ? 'No app is using the internet right now.' : 'Per-app traffic needs full mode (administrator rights).'));
      else appsCard.body.append(table([
        { label: 'App', get: a => h('span', { title: a.app }, a.label) },
        { label: 'Download', r: true, get: a => fmtRate(a.down) },
        { label: 'Upload', r: true, get: a => fmtRate(a.up) },
      ], d.apps));
    };
    liveSubs.add(onLive);
    if (lastLive) onLive(lastLive);
    onCleanup(() => { liveSubs.delete(onLive); pingChart.destroy(); trafficChart.destroy(); });
  }

  const DNS_OWNERS = [
    ['Google', /^(8\.8\.(8\.8|4\.4)|2001:4860:4860:)/], ['Cloudflare', /^(1\.[01]\.[01]\.[123]|2606:4700:4700:)/], ['Quad9', /^(9\.9\.9\.|149\.112\.112\.|2620:fe:)/],
    ['OpenDNS', /^(208\.67\.22[02]\.|2620:119:)/], ['AdGuard', /^(94\.140\.1[45]\.|2a10:50c0:)/],
  ];
  const dnsOwner = s => s.router ? 'Your router' : (DNS_OWNERS.find(o => o[1].test(s.ip)) || ['Other'])[0];

  function renderDns(el, d) {
    clear(el);
    const list = (d.net && d.net.dnsServers) || [];
    if (!list.length) { el.append(h('p', { class: 'muted' }, 'Windows reports no DNS server for this connection.')); return; }
    const grade = s => {
      if (!s.n) return -1;
      if (s.avg == null) return 4;
      const g = lower(s.avg, [20, 50, 100, 250]), pct = 100 * s.fail / s.n;
      return pct >= 20 ? 4 : pct >= 5 ? Math.max(g, 3) : g;
    };
    el.append(table([
      { label: 'Provider', get: s => h('b', {}, dnsOwner(s)) },
      { label: 'Address', get: s => s.ip },
      { label: 'Type', get: s => s.v6 ? 'IPv6' : 'IPv4' },
      { label: 'Last answer', r: true, get: s => s.last != null ? fmtMs(s.last) : s.n ? 'No reply' : '–' },
      { label: 'Average', r: true, get: s => s.avg != null ? fmtMs(s.avg) : '–' },
      { label: 'Failed', r: true, get: s => s.n ? `${s.fail} of ${s.n}` : '–' },
      { label: 'Verdict', get: s => s.n ? chip(grade(s)) : h('span', { class: 'muted' }, 'Checking…') },
    ], list),
    h('p', { class: 'small muted', style: 'margin-top:10px' }, 'Good is under 50 ms. DNS turns names like google.com into addresses. Slow DNS delays logins, matchmaking and opening websites; it doesn\'t change your ping in a match.'));
  }

  function renderHero(el, d, raw) {
    const online = d.status.online;
    const st = online ? statusOf(d.status.grade) : 'critical';
    el.className = `card hero ${st}`;
    const net = d.net || {};
    const facts = [];
    if (net.kind === 'Wi-Fi' && net.wifi) {
      facts.push(h('span', { class: 'pill' }, icon('wifi'), h('b', {}, 'Wi-Fi'),
        [net.wifi.band, net.wifi.rssi ? `${net.wifi.rssi} dBm` : null].filter(Boolean).join(' · ')));
    } else if (net.kind) {
      facts.push(h('span', { class: 'pill' }, icon(net.kind === 'Ethernet' ? 'cable' : 'globe'), h('b', {}, net.kind),
        net.speedMbps ? (net.speedMbps >= 1000 ? `${+(net.speedMbps / 1000).toFixed(1)} Gbps link` : `${net.speedMbps} Mbps link`) : ''));
    }
    if (net.gateway) facts.push(h('span', { class: 'pill' }, icon('router'), 'Router ', h('b', {}, net.gateway)));
    if (net.isp && net.isp.org) facts.push(h('span', { class: 'pill' }, icon('globe'), h('b', {}, net.isp.org.replace(/^AS\d+\s+/, '')), net.isp.place ? ` · ${net.isp.place}` : ''));
    if (net.dns && net.dns.length) {
      const v4 = net.dns.filter(x => !x.includes(':')), who = dnsOwner({ ip: (v4[0] || net.dns[0]), router: (v4[0] || net.dns[0]) === net.gateway });
      facts.push(h('span', { class: 'pill' }, 'DNS ', h('b', {}, (who === 'Other' ? '' : who + ' ') + (v4.length ? v4 : net.dns).slice(0, 2).join(', '))));
    }

    const gameOn = d.game && d.game.match;
    let figure = null, figLabel = '';
    if (raw && raw.t && raw.t.length) {
      const key = gameOn ? 'game' : 'inet';
      const arr = raw[key] || [];
      let sum = 0, cnt = 0;
      for (let i = Math.max(0, arr.length - 5); i < arr.length; i++) if (isNum(arr[i])) { sum += arr[i]; cnt++; }
      if (cnt) figure = sum / cnt;
      figLabel = gameOn ? (d.game.match.pingMode === 'hop' ? 'Ping toward game server now' : 'Ping to game server now') : 'Internet ping now';
    }
    clear(el).append(
      h('div', { class: 'orb' }, icon(st)),
      h('div', {},
        h('h1', {}, d.status.headline),
        h('p', { class: 'reason' }, online ? d.status.reason : `${d.status.reason} Offline since ${fTimeS(d.status.outageSince)}.`),
        h('div', { class: 'facts' }, facts)),
      h('div', { class: 'figure' },
        h('div', { class: 'value' }, figure == null ? '–' : figure < 1 ? '<1' : String(Math.round(figure)), h('small', {}, 'ms')),
        h('div', { class: 'label' }, online ? figLabel : 'No reply from the internet')));
  }

  function renderLimited(el, d) {
    clear(el);
    if (d.etw === 'on') return;
    const box = h('div', { class: 'banner' }, icon('warn'),
      h('div', { class: 'grow' },
        h('b', {}, 'Limited mode. '),
        d.etw.startsWith('error') ? `The Windows network trace couldn't start (${d.etw.slice(7)}). ` : 'LagLens is running without administrator rights. ',
        'Ping, packet loss, router and DNS checks work, but game servers, game freezes and per-app traffic are not visible.'),
      app.init && !app.init.elevated ? h('button', { class: 'btn primary small', type: 'button', onclick: () => api('app.restartAdmin').catch(showError) }, 'Restart as administrator') : null);
    el.append(box);
  }

  function renderGame(el, d, routeOpen, setRoute) {
    const g = d.game;
    el.hidden = !g;
    if (!g) return;
    const m = g.match;
    clear(el);
    const head = h('div', { class: 'title' }, icon('game'), h('h2', {}, g.name), h('span', { class: 'live-badge' }, `Playing for ${fmtDur(d.t - g.since)}`));
    const server = h('div', { class: 'server' });
    if (m) {
      server.append(
        h('span', { class: 'pill' }, icon('server'), 'Server ', h('b', {}, ep(m.ip, m.port)), ` ${m.proto}`),
        m.place ? h('span', { class: 'pill' }, icon('globe'), h('b', {}, m.place)) : h('span', { class: 'pill' }, 'Location unknown'),
        m.owner ? h('span', { class: 'pill' }, 'Hosted by ', h('b', {}, m.owner)) : null,
        h('span', { class: 'pill' }, `On this server ${fmtDur(d.t - m.since)}`));
    } else {
      server.append(h('span', { class: 'pill' }, d.etw === 'on' ? 'No game server in use: offline, in menus or loading' : 'Game server not visible in limited mode'));
    }
    const notes = [];
    if (m && m.pingMode === 'hop') notes.push(h('p', { class: 'small muted', style: 'margin-top:8px' }, `This server ignores ping, so LagLens pings the last router in front of it (${m.pingTarget}). Game freezes below are measured from the game's own traffic.`));
    if (m && m.pingMode === 'none') notes.push(h('p', { class: 'small muted', style: 'margin-top:8px' }, 'This server ignores ping and no router in front of it answers either. Game freezes below are still measured from the game\'s own traffic.'));
    const stat = (v, k) => [h('div', { class: 'v' }, v), h('div', { class: 'k' }, k)];
    const stats = h('div', { class: 'stats' },
      h('div', {}, stat(m && m.tick ? `${Math.round(m.tick)}/s` : '–', 'Server updates')),
      h('div', {}, stat(m ? `${d.p.gin}/${d.p.gout}` : '–', 'Packets in/out now')),
      h('div', {}, stat(String(g.stalls), 'Game freezes')),
      h('div', {}, stat(String(g.hitches), 'PC hitches')));
    el.append(h('div', { class: 'game' }, h('div', {}, head, server, notes), stats));
    if (m && m.route && m.route.length) {
      const btn = h('button', { class: 'btn small ghost', type: 'button', style: 'margin-top:10px' }, icon('route'), routeOpen ? 'Hide route to server' : 'Show route to server');
      btn.addEventListener('click', () => setRoute && setRoute(!routeOpen));
      el.append(btn);
      if (routeOpen) el.append(h('div', { style: 'margin-top:10px' }, hopsTable(m.route)));
    }
  }

  // ================================================================ My games
  const addGameButton = () => h('button', { class: 'btn', type: 'button', onclick: showMyGames }, icon('game'), 'Add my game');

  async function showMyGames() {
    const o = $('#overlay');
    const back = document.activeElement;
    let data;
    try { data = await api('games.list'); } catch (e) { showError(e); return; }
    const mine = h('div'), open = h('div');
    const onKey = e => { if (e.key === 'Escape') close(); };
    const onBack = e => { if (e.target === o) close(); };
    function close() {
      o.hidden = true;
      clear(o);
      o.removeEventListener('mousedown', onBack);
      document.removeEventListener('keydown', onKey);
      if (back && back.isConnected) back.focus();
    }
    const call = async (m, p, msg) => {
      try { data = await api(m, p); render(); if (msg) toast(msg); } catch (e) { showError(e); }
    };
    function openRow(a) {
      const text = h('div', { class: 'grow' }, h('b', {}, a.known || a.title), h('div', { class: 'd mono' }, a.exe));
      if (a.known) return h('div', { class: 'setting' }, text, h('span', { class: 'small muted nowrap' }, 'Already recognised'));
      const row = h('div', { class: 'setting' });
      const pick = h('button', { class: 'btn', type: 'button', 'aria-label': `Add ${a.title}` }, 'Add');
      pick.addEventListener('click', () => {
        const name = h('input', { class: 'input', type: 'text', maxlength: '60', 'aria-label': 'Name of the game', value: a.title.slice(0, 60) });
        const form = h('form', { class: 'gform' }, name,
          h('button', { class: 'btn primary', type: 'submit' }, 'Save'),
          h('button', { class: 'btn', type: 'button', onclick: () => { row.replaceWith(openRow(a)); } }, 'Cancel'));
        form.addEventListener('submit', e => {
          e.preventDefault();
          call('games.add', { exe: a.exe, name: name.value }, `${name.value.trim() || a.exe} added. LagLens now treats it as a game.`);
        });
        clear(row).append(form);
        name.focus();
        name.select();
      });
      row.append(text, pick);
      return row;
    }
    function render() {
      clear(mine);
      if (data.mine.length) mine.append(h('h3', {}, 'Games you added'), ...data.mine.map(g => h('div', { class: 'setting' },
        h('div', { class: 'grow' }, h('b', {}, g.name), h('div', { class: 'd mono' }, g.exe)),
        g.running ? h('span', { class: 'live-badge' }, 'Running') : null,
        h('button', { class: 'btn danger', type: 'button', 'aria-label': `Remove ${g.name}`, onclick: () => call('games.remove', { exe: g.exe }, `${g.name} removed. Its past sessions stay.`) }, 'Remove'))));
      clear(open).append(h('h3', {}, 'Open apps'), ...(data.open.length ? data.open.map(openRow)
        : [h('p', { class: 'muted', style: 'margin-top:8px' }, 'No other apps are open. Start your game, then press Refresh.')]));
    }
    render();
    const done = h('button', { class: 'btn primary', type: 'button', onclick: close }, 'Done');
    clear(o).append(h('div', { class: 'box games', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Add my game' },
      h('h2', {}, 'Add my game'),
      h('p', { class: 'muted' }, 'Start your game, switch back here with Alt+Tab, and add it. LagLens records a session every time it runs, even offline or in a small window. Offline games show FPS and PC results only, because there is no server to measure.'),
      mine, open,
      h('div', { class: 'row-actions' }, done, h('button', { class: 'btn', type: 'button', onclick: () => call('games.list', {}) }, icon('refresh'), 'Refresh'))));
    o.addEventListener('mousedown', onBack);
    document.addEventListener('keydown', onKey);
    o.hidden = false;
    done.focus();
  }

  // ================================================================ page: Game sessions
  async function pageSessions(root, arg) {
    root.append(pageHead('Game sessions', 'Every time you played with LagLens running: the servers, the ping, and what went wrong.', addGameButton()));
    const list = await api('sessions', { limit: 300 });
    if (!list.length) {
      root.append(h('section', { class: 'card' }, h('div', { class: 'empty-state' }, icon('game'),
        h('h3', {}, 'No games yet'),
        h('p', {}, 'Play a game with LagLens running. It recognises THE FINALS, VALORANT, CS2, Fortnite, Apex Legends and more by name, and most other online games by their traffic. For an offline or windowed game, use "Add my game".'))));
      return;
    }
    const listEl = h('div', { class: 'slist' });
    const detail = h('div', { class: 'stack' });
    root.append(h('div', { class: 'split' }, listEl, detail));
    let selected = arg && arg.id ? arg.id : list[0].id;
    const buttons = new Map();
    for (const s of list) {
      const sum = s.summary || {};
      const b = h('button', { type: 'button', class: 'sitem' },
        h('div', { class: 'r1' }, h('span', { class: 'name' }, s.game), s.active ? h('span', { class: 'live-badge' }, 'Live') : chip(sum.grade ?? -1)),
        h('div', { class: 'meta' }, `${fDateTime(s.t0)} · ${fmtDur(s.t1 - s.t0)}`),
        h('div', { class: 'nums' },
          h('span', {}, 'Ping ', h('b', {}, sum.ping || '–')),
          h('span', {}, 'Loss ', h('b', {}, sum.loss || '–')),
          h('span', {}, 'Freezes ', h('b', {}, sum.freezes || '–'))));
      b.addEventListener('click', () => { selected = s.id; markSel(); load(); });
      buttons.set(s.id, b);
      listEl.append(b);
    }
    function markSel() { for (const [id, b] of buttons) b.classList.toggle('sel', id === selected); }
    let charts = [];
    onCleanup(() => charts.forEach(c => c.destroy()));
    async function load() {
      detail.classList.add('loading');
      try {
        const d = await api('session', { id: selected });
        charts.forEach(c => c.destroy());
        charts = [];
        clear(detail);
        renderSession(detail, d, charts);
      } catch (e) { showError(e); } finally { detail.classList.remove('loading'); }
    }
    markSel();
    await load();
  }

  function renderSession(el, d, charts) {
    const s = d.session, a = d.assessment;
    el.append(h('div', { class: 'page-head' },
      h('div', {}, h('h1', {}, s.game), h('div', { class: 'sub' }, `${fDateTime(s.t0)} – ${fTime(s.t1)} · ${fmtDur(s.t1 - s.t0)} · recognised as ${s.how}${s.active ? ' · still playing' : ''}`)),
      h('div', { class: 'row-actions' }, h('button', { class: 'btn primary', type: 'button', onclick: () => go('report', { kind: 'session', id: s.id }) }, icon('report'), 'Make AI report'))));
    el.append(verdictBanner(a));
    if (a.cause) el.append(causeCard(a.cause));
    const f = card('What LagLens found', 'Most serious first, in plain words');
    f.body.append(findingsList(a.findings));
    el.append(f.el);
    const m = card('The numbers', 'Hover a measure to see what it means');
    m.body.append(metricsTable(a.metrics));
    el.append(m.el);

    const pc = card('Ping during the session', 'Every second while you played', tableButton(() => ping));
    const ping = new TimeChart(pc.body, { series: pingSeries(), markers: { freeze: true, hitch: true, offline: true }, yFmt: fmtMs, axisFmt: axisMs, floor: 20, height: 250, zoom: true, refs: pingRefs, guide: PING_GUIDE });
    el.append(pc.el);
    ping.setData(d.series);
    charts.push(ping);
    if (a.pcMetrics && a.pcMetrics.length) {
      if (a.refresh) screenHz = a.refresh;
      const pcC = card('Your PC during the session', 'Processor, memory, graphics card and FPS while you played');
      pcC.body.append(h('div', { style: 'display:flex;align-items:center;gap:10px;margin:-4px 0 10px' }, chip(a.pcOverall), h('b', {}, a.pcHeadline)),
        h('p', { class: 'muted', style: 'margin:-4px 0 12px' }, a.pcReason), metricsTable(a.pcMetrics));
      el.append(pcC.el);
      charts.push(...pcSmallMultiples(el, d.series, { zoom: true, skipEmpty: true, height: 150 }));
    }

    const gc = card('Game traffic', 'Packets per second between your PC and the game server', tableButton(() => pk));
    const pk = new TimeChart(gc.body, {
      series: [{ key: 'gin', label: 'From the server', color: C.down }, { key: 'gout', label: 'To the server', color: C.up }],
      markers: { freeze: true, hitch: true }, yFmt: fmtPps, floor: 10, height: 170, zoom: true,
    });
    el.append(gc.el);
    pk.setData(d.series);
    charts.push(pk);

    if (d.matches && d.matches.length) {
      const sc = card('Servers you played on', 'A new server usually means a new match');
      sc.body.append(table([
        { label: 'Time', get: x => h('span', { class: 'nowrap' }, `${fTime(x.t0)}–${fTime(x.t1)}`) },
        { label: 'Server', get: x => h('span', { class: 'mono' }, `${ep(x.ip, x.port)}/${x.proto}`) },
        { label: 'Location', get: x => x.place || '–' },
        { label: 'Hosted by', get: x => h('span', { title: x.org || '' }, x.owner || '–') },
        { label: 'Ping avg / 95%', r: true, get: x => `${fmtMs(x.ping)} / ${fmtMs(x.p95)}` },
        { label: 'Loss', r: true, get: x => x.pingMode === 'none' ? 'n/a' : fmtPct(x.loss) },
        { label: 'Freezes', r: true, get: x => String(x.freezes) },
        { label: 'Updates', r: true, get: x => x.tick ? `${Math.round(x.tick)}/s` : '–' },
      ], d.matches));
      if (d.matches.some(x => x.pingMode === 'hop')) sc.body.append(h('p', { class: 'small faint', style: 'margin-top:8px' }, 'Some servers ignore ping; for those, LagLens measured the last router in front of the server.'));
      el.append(sc.el);
    }
    if (d.route && d.route.length) {
      const rc = card('Route to the game server', 'Traceroute repeated during the last match');
      rc.body.append(hopsTable(d.route));
      el.append(rc.el);
    }
    if (d.apps && d.apps.length) {
      const ac = card('Apps that used the internet during the session', 'Including the game itself');
      const max = Math.max(...d.apps.map(x => x.bin + x.bout), 1);
      ac.body.append(table([
        { label: 'App', get: x => h('span', { title: x.app }, x.label, x.isGame ? h('span', { class: 'faint' }, ' (the game)') : '') },
        { label: 'Downloaded', r: true, get: x => fmtBytes(x.bin) },
        { label: 'Uploaded', r: true, get: x => fmtBytes(x.bout) },
        { label: '', get: x => h('div', { class: 'bar' }, h('i', { style: `width:${Math.max(1, 100 * (x.bin + x.bout) / max)}%` })) },
      ], d.apps.slice(0, 12)));
      el.append(ac.el);
    }
  }

  // ================================================================ page: History
  async function pageHistory(root) {
    let range = '24h';
    const seg = h('div', { class: 'seg', role: 'group', 'aria-label': 'Time range' });
    const content = h('div', { class: 'stack' });
    root.append(pageHead('History', 'How your connection behaved over time, even while you weren\'t playing.'),
      h('div', { class: 'filters' }, seg), content);
    const ranges = [['1h', 'Last hour'], ['6h', '6 hours'], ['24h', '24 hours'], ['7d', '7 days'], ['30d', '30 days']];
    for (const [r, label] of ranges) {
      const b = h('button', { type: 'button', class: r === range ? 'on' : '' }, label);
      b.addEventListener('click', () => { range = r; for (const x of seg.children) x.classList.toggle('on', x === b); load(); });
      seg.append(b);
    }
    let charts = [];
    onCleanup(() => charts.forEach(c => c.destroy()));
    async function load() {
      content.classList.add('loading');
      try {
        const d = await api('history', { range });
        charts.forEach(c => c.destroy());
        charts = [];
        clear(content);
        const a = d.assessment;
        if (!a.seconds) {
          content.append(h('section', { class: 'card' }, h('div', { class: 'empty-state' }, icon('history'), h('h3', {}, 'No measurements in this period yet'),
            h('p', {}, 'LagLens keeps measuring while it runs in the tray. Come back later.'))));
          return;
        }
        content.append(verdictBanner(a));
        const tg = tileGrid();
        tg.update(a.metrics);
        content.append(tg.el);
        const f = card('What LagLens found');
        f.body.append(findingsList(a.findings));
        content.append(f.el);
        const pc = card('Ping', d.series.bucket > 1 ? `Averaged over ${fmtDur(d.series.bucket)} steps` : 'Every second', tableButton(() => ping));
        const ping = new TimeChart(pc.body, { series: pingSeries(), markers: { freeze: true, hitch: true, offline: true }, yFmt: fmtMs, axisFmt: axisMs, floor: 20, height: 250, zoom: true, refs: pingRefs, guide: PING_GUIDE });
        content.append(pc.el);
        ping.setData(d.series);
        const tc = card('Traffic on this PC', 'Download and upload, all apps together', tableButton(() => tr));
        const tr = new TimeChart(tc.body, { series: trafficSeries(), yFmt: fmtRate, axisFmt: fmtAxisRate, floor: 125000, height: 170, zoom: true, guide: TRAFFIC_GUIDE });
        content.append(tc.el);
        tr.setData(d.series);
        charts = [ping, tr];
        if (a.pcMetrics && a.pcMetrics.length) {
          const pcC = card('Your PC in this period', a.pcHeadline);
          pcC.body.append(h('p', { class: 'muted', style: 'margin:-4px 0 12px' }, a.pcReason), metricsTable(a.pcMetrics));
          content.append(pcC.el);
          charts.push(...pcSmallMultiples(content, d.series, { zoom: true, skipEmpty: true, height: 140 }));
        }
        const ec = card('Events', 'Internet drops and network changes');
        if (!d.events.length) ec.body.append(h('p', { class: 'muted' }, 'No internet drops or network changes in this period.'));
        else ec.body.append(table([
          { label: 'When', get: e => h('span', { class: 'nowrap' }, fDateTime(e.ts)) },
          { label: 'How long', r: true, get: e => e.end ? fmtDur(Math.max(1, e.end - e.ts)) : '' },
          { label: 'What happened', get: e => h('div', {}, h('b', {}, e.title), h('div', { class: 'muted small' }, e.detail)) },
        ], d.events));
        const sc = card('Games played', 'Open a session for the details');
        if (!d.sessions.length) sc.body.append(h('p', { class: 'muted' }, 'No games in this period.'));
        else sc.body.append(table([
          { label: 'Started', get: s => fDateTime(s.t0) },
          { label: 'Game', get: s => s.game },
          { label: 'Length', r: true, get: s => fmtDur(s.t1 - s.t0) },
        ], d.sessions.slice().reverse(), { onclick: s => go('sessions', { id: s.id }) }));
        content.append(h('div', { class: 'grid cols-2' }, ec.el, sc.el));
      } catch (e) { showError(e); } finally { content.classList.remove('loading'); }
    }
    await load();
  }

  // ================================================================ page: Apps
  async function pageApps(root) {
    let range = '24h';
    const seg = h('div', { class: 'seg', role: 'group', 'aria-label': 'Time range' });
    const content = h('div');
    root.append(pageHead('Apps', 'Which programs on this PC used the internet, and where they connected to.'),
      h('div', { class: 'filters' }, seg), content);
    for (const [r, label] of [['1h', 'Last hour'], ['24h', '24 hours'], ['7d', '7 days'], ['30d', '30 days']]) {
      const b = h('button', { type: 'button', class: r === range ? 'on' : '' }, label);
      b.addEventListener('click', () => { range = r; for (const x of seg.children) x.classList.toggle('on', x === b); load(); });
      seg.append(b);
    }
    async function load() {
      content.classList.add('loading');
      try {
        const list = await api('apps', { range });
        clear(content);
        const c = card('Data used per app', 'Click an app to see where it connected');
        content.append(c.el);
        if (!list.length) {
          c.body.append(h('p', { class: 'muted' }, app.init && app.init.etw === 'on' ? 'No app traffic recorded in this period yet.' : 'Per-app traffic needs full mode (administrator rights).'));
          return;
        }
        const max = Math.max(...list.map(x => x.bin + x.bout), 1);
        const tbody = h('tbody');
        for (const x of list) {
          const tr = h('tr', { class: 'click' },
            h('td', {}, h('span', { title: x.app }, x.label), h('div', { class: 'faint small' }, x.app.replace(/^svchost\.exe:/, 'svchost.exe · '))),
            h('td', { class: 'r' }, fmtBytes(x.bin)),
            h('td', { class: 'r' }, fmtBytes(x.bout)),
            h('td', { class: 'r' }, fmtBytes(x.bin + x.bout)),
            h('td', { style: 'width:30%' }, h('div', { class: 'bar' }, h('i', { style: `width:${Math.max(0.5, 100 * (x.bin + x.bout) / max)}%` }))));
          let open = null;
          tr.addEventListener('click', async () => {
            if (open) { open.remove(); open = null; tr.classList.remove('sel'); return; }
            tr.classList.add('sel');
            const cell = h('td', { colspan: '5' }, h('p', { class: 'muted' }, 'Loading…'));
            open = h('tr', {}, cell);
            tr.after(open);
            try {
              const flows = await api('app.flows', { app: x.app, range });
              clear(cell).append(flows.length ? flowTable(flows) : h('p', { class: 'muted' }, 'No connection details kept for this period.'));
            } catch (e) { showError(e); }
          });
          tbody.append(tr);
        }
        c.body.append(h('div', { class: 'table-wrap' }, h('table', { class: 't' },
          h('thead', {}, h('tr', {}, h('th', {}, 'App'), h('th', { class: 'r' }, 'Downloaded'), h('th', { class: 'r' }, 'Uploaded'), h('th', { class: 'r' }, 'Total'), h('th', {}, 'Share'))),
          tbody)));
      } catch (e) { showError(e); } finally { content.classList.remove('loading'); }
    }
    await load();
  }

  function flowTable(flows) {
    return table([
      { label: 'Connected to', get: f => h('span', { class: 'mono' }, `${ep(f.ip, f.port)}/${f.proto}`) },
      {
        label: 'Who / where', get: f => {
          const span = h('span', { class: 'muted' }, [f.host, f.owner, f.place].filter(Boolean).join(' · ') || '');
          if (!f.host && !f.owner && !f.place) {
            const b = h('button', { class: 'btn small ghost', type: 'button' }, 'Look up');
            b.addEventListener('click', async ev => {
              ev.stopPropagation();
              b.disabled = true;
              try {
                const r = await api('lookup', { ip: f.ip });
                span.textContent = r ? [r.host, r.owner, r.place].filter(Boolean).join(' · ') || 'Nothing found' : 'Nothing found';
                b.remove();
              } catch (e) { showError(e); b.disabled = false; }
            });
            return h('span', {}, span, b);
          }
          return span;
        },
      },
      { label: 'Down', r: true, get: f => fmtBytes(f.bin) },
      { label: 'Up', r: true, get: f => fmtBytes(f.bout) },
    ], flows);
  }

  // ================================================================ page: AI report
  async function pageReport(root, arg) {
    root.append(pageHead('AI report', 'Make one file that explains your connection to an AI assistant, which can then tell you what is wrong in plain words.'));
    const sessions = await api('sessions', { limit: 100 }).catch(() => []);
    let choice = arg && arg.kind === 'session' ? 'pick' : sessions.length ? 'last' : '24h';
    let pickId = arg && arg.id ? arg.id : sessions.length ? sessions[0].id : 0;

    const choices = h('div', { class: 'choices' });
    const options = [
      ['last', 'My last game session', sessions.length ? `${sessions[0].game}, ${fDateTime(sessions[0].t0)}` : 'No game sessions yet', !sessions.length],
      ['pick', 'A specific game session', 'Choose it below', !sessions.length],
      ['24h', 'The last 24 hours', 'Everything: drops, slow periods, games', false],
      ['7d', 'The last 7 days', 'Good for problems that come and go', false],
    ];
    const sel = h('select', { class: 'input', style: 'margin-top:8px;max-width:420px' },
      sessions.map(s => h('option', { value: String(s.id) }, `${s.game}: ${fDateTime(s.t0)} (${fmtDur(s.t1 - s.t0)})`)));
    sel.value = String(pickId);
    sel.addEventListener('change', () => { pickId = +sel.value; });
    for (const [id, title, desc, disabled] of options) {
      const input = h('input', { type: 'radio', name: 'rk', value: id });
      input.checked = id === choice;
      input.disabled = disabled;
      const row = h('label', { class: `choice${id === choice ? ' on' : ''}`, style: disabled ? 'opacity:.5' : '' }, input, h('div', {}, h('div', {}, title), h('div', { class: 'd' }, desc)));
      input.addEventListener('change', () => {
        choice = id;
        for (const c of choices.children) c.classList.toggle('on', c.contains(input) && input.checked);
        sel.hidden = choice !== 'pick';
      });
      choices.append(row);
    }
    sel.hidden = choice !== 'pick';

    const createBtn = h('button', { class: 'btn primary', type: 'button' }, icon('report'), 'Create report');
    const out = h('div', { hidden: true, style: 'margin-top:14px;display:grid;gap:10px' });
    const preview = h('pre', { class: 'preview' });
    const meta = h('div', { class: 'muted small' });
    const saved = h('div', { class: 'small' });
    const saveBtn = h('button', { class: 'btn primary', type: 'button' }, icon('download'), 'Save to "LagLens Reports"');
    const saveAsBtn = h('button', { class: 'btn', type: 'button' }, 'Save as…');
    const copyBtn = h('button', { class: 'btn', type: 'button' }, icon('copy'), 'Copy text');
    out.append(h('div', { class: 'row-actions' }, saveBtn, saveAsBtn, copyBtn, meta), saved, preview);

    saveBtn.addEventListener('click', async () => {
      try { const r = await api('report.save'); saved.textContent = `Saved: ${r.path}`; toast('Report saved. The folder is open in Explorer.'); } catch (e) { showError(e); }
    });
    saveAsBtn.addEventListener('click', async () => {
      try { const r = await api('report.save', { dialog: true }); if (r.path) { saved.textContent = `Saved: ${r.path}`; toast('Report saved.'); } } catch (e) { showError(e); }
    });
    copyBtn.addEventListener('click', async () => {
      try { await api('report.copy'); toast('Report copied. Paste it into the AI chat.'); } catch (e) { showError(e); }
    });
    createBtn.addEventListener('click', async () => {
      createBtn.disabled = true;
      createBtn.lastChild.textContent = 'Creating…';
      try {
        const p = choice === 'last' ? { kind: 'session', id: sessions[0].id } : choice === 'pick' ? { kind: 'session', id: pickId } : { kind: 'range', range: choice };
        const r = await api('report.create', p);
        preview.textContent = r.text;
        meta.textContent = `${r.name} · ${fmtBytes(r.size)}`;
        saved.textContent = '';
        out.hidden = false;
      } catch (e) { showError(e); } finally {
        createBtn.disabled = false;
        createBtn.lastChild.textContent = 'Create report';
      }
    });

    const question = (app.init && app.init.question) || '';
    const qBtn = h('button', { class: 'btn', type: 'button' }, icon('copy'), 'Copy question');
    qBtn.addEventListener('click', () => api('copy', { text: question }).then(() => toast('Question copied.')).catch(showError));
    const aiLink = (label, url) => h('button', { class: 'btn', type: 'button', onclick: () => api('open.url', { url }).catch(showError) }, icon('external'), label);

    const steps = h('section', { class: 'card' }, h('div', { class: 'steps' },
      h('div', { class: 'step' }, h('div', { class: 'n' }, '1'), h('div', {}, h('h3', {}, 'Choose what to include'), choices, sel)),
      h('div', { class: 'step' }, h('div', { class: 'n' }, '2'), h('div', {}, h('h3', {}, 'Create the report'),
        h('p', { class: 'muted', style: 'margin:4px 0 10px' }, 'One Markdown (.md) file with the verdict, the findings, your setup, the game servers, the routes and a minute-by-minute timeline.'),
        createBtn, out)),
      h('div', { class: 'step' }, h('div', { class: 'n' }, '3'), h('div', {}, h('h3', {}, 'Give it to an AI'),
        h('p', { class: 'muted', style: 'margin:4px 0 10px' }, 'Open ChatGPT, Claude or Gemini, attach the saved file (or paste the copied text), and ask:'),
        h('div', { class: 'question' }, `“${question}”`),
        h('div', { class: 'row-actions', style: 'margin-top:10px' }, qBtn, aiLink('ChatGPT', 'https://chatgpt.com/'), aiLink('Claude', 'https://claude.ai/'), aiLink('Gemini', 'https://gemini.google.com/'))))));
    root.append(steps,
      h('div', { class: 'banner info' }, icon('shield'), h('div', { class: 'grow small' },
        'The report has no passwords, files or your public IP address. It does include your router\'s local address, your internet provider\'s name, the game servers\' addresses and the names of apps that used the internet.')));
    if (arg && arg.kind === 'session') createBtn.click();
  }

  // ================================================================ page: Settings
  async function pageSettings(root) {
    const init = await api('init');
    app.init = init;
    const s = init.settings;
    root.append(pageHead('Settings', `LagLens ${init.version}`));

    const full = init.etw === 'on';
    const mode = card('Access level');
    mode.body.append(h('div', { class: 'setting' },
      h('div', {}, h('div', {}, h('b', {}, full ? 'Full mode' : 'Limited mode')),
        h('div', { class: 'd' }, full
          ? 'LagLens runs with administrator rights and reads Windows\' own network event trace, so it sees which server each game talks to, game freezes, and the traffic of every app.'
          : `LagLens runs without the Windows network trace${init.etw.startsWith('error') ? ` (${init.etw.slice(7)})` : ''}. Ping, loss, router and DNS checks still work.`)),
      !init.elevated ? h('button', { class: 'btn primary', type: 'button', onclick: () => api('app.restartAdmin').catch(showError) }, 'Restart as administrator') : chip(0, 'Active')));
    mode.body.append(h('div', { class: 'setting' }, h('div', {}, h('div', {}, h('b', {}, 'Safe with anti-cheat')),
      h('div', { class: 'd' }, 'LagLens never opens, reads or injects into a game, installs no driver and draws no overlay. It only uses network statistics that Windows already collects (the same ones Resource Monitor shows) and normal pings.')), h('span', { class: 'big-ic' }, icon('shield'))));

    const toggle = (key, title, desc, value, disabled) => {
      const input = h('input', { type: 'checkbox', role: 'switch', 'aria-label': title });
      input.checked = !!value;
      input.disabled = !!disabled;
      input.addEventListener('change', async () => {
        try { await api('settings.set', { key, value: input.checked }); toast('Saved.'); }
        catch (e) { input.checked = !input.checked; showError(e); }
      });
      return h('div', { class: 'setting' }, h('div', {}, h('div', {}, h('b', {}, title)), h('div', { class: 'd' }, desc)),
        h('label', { class: 'switch' }, input, h('span')));
    };
    const general = card('Startup and alerts');
    general.body.append(
      toggle('startWithWindows', 'Start with Windows', init.installed
        ? 'Starts LagLens in the tray when you sign in, with administrator rights and without a prompt (through Windows Task Scheduler).'
        : 'Available after LagLens is installed (run the downloaded LagLens.exe once).', s.startWithWindows && init.installed, !init.installed || !init.elevated),
      toggle('notifications', 'Notifications', 'Tells you when the internet drops or comes back, and gives a short summary after each game.', s.notifications));
    const privacy = card('Privacy');
    privacy.body.append(toggle('onlineLookups', 'Look up server locations and your provider',
      'Asks ipinfo.io (or ipwho.is as a backup) where game servers are and who runs them, and the name of your internet provider. Only server addresses are sent; everything else stays on this PC.', s.onlineLookups));

    const keep = h('select', { class: 'input' }, [7, 14, 30, 60].map(n => h('option', { value: String(n) }, `${n} days`)));
    keep.value = String([7, 14, 30, 60].includes(s.keepDetailDays) ? s.keepDetailDays : 14);
    keep.addEventListener('change', () => api('settings.set', { key: 'keepDetailDays', value: +keep.value }).then(() => toast('Saved.')).catch(showError));
    const data = card('History and files');
    data.body.append(
      h('div', { class: 'setting' }, h('div', {}, h('div', {}, h('b', {}, 'Keep second-by-second history for')),
        h('div', { class: 'd' }, 'Older data is kept as one-minute summaries for a year. Uses about 5 MB per day.')), keep),
      h('div', { class: 'setting' }, h('div', {}, h('div', {}, h('b', {}, 'Data folder')), h('div', { class: 'd mono' }, init.dataDir)),
        h('button', { class: 'btn', type: 'button', onclick: () => api('open.data') }, icon('folder'), 'Open')),
      h('div', { class: 'setting' }, h('div', {}, h('div', {}, h('b', {}, 'Reports folder')), h('div', { class: 'd mono' }, init.reportsDir)),
        h('button', { class: 'btn', type: 'button', onclick: () => api('open.reports') }, icon('folder'), 'Open')),
      h('div', { class: 'setting' }, h('div', {}, h('div', {}, h('b', {}, 'Delete all history')), h('div', { class: 'd' }, 'Removes every measurement, game session and event. Settings and saved reports stay.')),
        h('button', {
          class: 'btn danger', type: 'button', onclick: async () => {
            if (!confirm('Delete all LagLens history? This cannot be undone.')) return;
            try { await api('data.delete'); toast('History deleted.'); } catch (e) { showError(e); }
          },
        }, 'Delete')));

    const about = card('About');
    about.body.append(
      h('p', { class: 'muted' }, 'LagLens watches your connection every second: your router, your internet, and the servers of the games you play, and explains problems in plain words.'),
      h('p', { class: 'muted small', style: 'margin-top:8px' }, 'Charts by uPlot (MIT License, © Leon Sorokin). Pings and traceroutes use Windows\' built-in ICMP; traffic data comes from the Microsoft-Windows-Kernel-Network event trace.'),
      h('div', { class: 'row-actions', style: 'margin-top:14px' },
        init.installed ? h('button', { class: 'btn danger', type: 'button', onclick: () => api('app.uninstall').catch(showError) }, 'Uninstall LagLens…') : null,
        h('button', { class: 'btn', type: 'button', onclick: () => { if (confirm('Exit LagLens? It stops monitoring until you start it again.')) api('app.exit'); } }, icon('exit'), 'Exit LagLens')));
    const modeCard = card('Mode', 'How much LagLens measures. You can also switch it from the tray menu.');
    const mc = h('div', { class: 'choices' });
    for (const [id, title, desc] of [
      ['light', 'Light', 'Network only: ping, loss, game server and freezes, plus CPU and memory every 5 seconds. Uses the least memory and CPU.'],
      ['standard', 'Standard (recommended)', 'Adds the graphics card, temperatures, disk and per-app CPU every 2 seconds, and FPS / stutters while a game runs.'],
      ['detailed', 'Detailed', 'Everything every second, and FPS for any full-screen app, not only games.'],
    ]) {
      const input = h('input', { type: 'radio', name: 'mode', value: id });
      input.checked = s.mode === id;
      const row = h('label', { class: `choice${s.mode === id ? ' on' : ''}` }, input, h('div', {}, h('div', {}, title), h('div', { class: 'd' }, desc)));
      input.addEventListener('change', async () => {
        try {
          await api('settings.set', { key: 'mode', value: id });
          for (const c of mc.children) c.classList.toggle('on', c.contains(input));
          toast('Mode changed.');
        } catch (e) { showError(e); }
      });
      mc.append(row);
    }
    modeCard.body.append(mc, toggle('closeDashboardInGame', 'Close this window when a game starts',
      'Frees the window\'s memory while you play. LagLens keeps recording in the background; open it again from the tray icon.', s.closeDashboardInGame));

    const phoneCard = card('Phone app', 'See LagLens on your Android phone while you play');
    const phoneBody = h('div');
    phoneCard.body.append(phoneBody);
    const renderPhone = st => {
      clear(phoneBody);
      const sw = h('input', { type: 'checkbox', role: 'switch', 'aria-label': 'Phone app' });
      sw.checked = !!st.enabled;
      sw.disabled = !st.elevated;
      sw.addEventListener('change', async () => {
        try { renderPhone(await api('phone.enable', { value: sw.checked })); } catch (e) { sw.checked = !sw.checked; showError(e); }
      });
      phoneBody.append(h('div', { class: 'setting' },
        h('div', {}, h('div', {}, h('b', {}, 'Let my phone see LagLens')),
          h('div', { class: 'd' }, 'Your phone reads the live status over the network both are on. Works whether Windows calls the network Public or Private. Only devices on the same network can connect, and only after pairing with a PIN shown here.')),
        h('label', { class: 'switch' }, sw, h('span'))));
      if (!st.enabled) return;
      const addr = st.addresses && st.addresses.length ? st.addresses.map(a => `${a}:${st.port}`).join(' or ') : 'this PC\'s address';
      const pinBox = st.pin
        ? h('div', { style: 'margin-top:8px' }, h('div', { class: 'pin' }, `${st.pin.slice(0, 3)} ${st.pin.slice(3)}`),
          h('div', { class: 'small muted' }, `Pairing PIN, valid for about ${Math.max(1, Math.round((st.pinUntil - Date.now() / 1000) / 60))} more minutes, one use`))
        : h('p', { class: 'muted', style: 'margin-top:8px' }, 'No pairing PIN active. Press "New PIN" to pair a phone.');
      phoneBody.append(h('div', { class: 'setting' },
        h('div', {}, h('div', {}, h('b', {}, 'Pair a phone')),
          h('div', { class: 'd' }, `Install the LagLens phone app (LagLens-Phone.apk) on your phone. If you don't have the file, the phone's browser can download it from http://${(st.addresses && st.addresses[0]) || 'this-pc'}:${st.port}/app. Open the app on the same Wi-Fi: it finds this PC (${st.pc}) by itself; if it doesn't, type ${addr}. Then enter this PIN.`),
          pinBox),
        h('button', { class: 'btn', type: 'button', onclick: async () => { try { renderPhone(await api('phone.newPin')); } catch (e) { showError(e); } } }, 'New PIN')));
      if (st.phones && st.phones.length)
        phoneBody.append(h('div', { style: 'margin-top:8px' }, h('b', {}, 'Paired phones'), table([
          { label: 'Phone', get: x => x.name },
          { label: 'Paired', get: x => fDateTime(x.added) },
          { label: 'Last seen', get: x => ago(x.lastSeen) },
          { label: '', get: x => h('button', { class: 'btn small danger', type: 'button', onclick: async () => { try { renderPhone(await api('phone.remove', { id: x.id })); } catch (e) { showError(e); } } }, 'Remove') },
        ], st.phones)));
    };
    renderPhone(init.phone || {});
    const phoneTimer = setInterval(() => {
      if (!document.body.contains(phoneBody)) return;
      api('phone.status').then(renderPhone).catch(() => { });
    }, 5000);
    onCleanup(() => clearInterval(phoneTimer));

    const games = card('My games', 'Games LagLens doesn\'t recognise by itself');
    games.body.append(h('div', { class: 'setting' },
      h('div', {}, h('div', {}, h('b', {}, 'Add or remove games')),
        h('div', { class: 'd' }, 'For offline games, games in a small window, and online games LagLens misses, such as Minecraft Java.')), addGameButton()));

    root.append(mode.el, modeCard.el, games.el, general.el, phoneCard.el, privacy.el, data.el, about.el);
  }


  // ================================================================ PC pieces
  let screenHz = 0;
  const pct = v => isNum(v) ? `${Math.round(v)}%` : '–';
  const pcChartDefs = () => [
    { key: 'cpu', title: 'CPU load', fmt: pct, yMax: 100, refs: [{ value: 90, label: 'Stutter risk above 90%' }],
      guide: 'Lower is better. Above the dashed 90% line games can stutter and even network data gets handled late.' },
    { key: 'gpu', title: 'Graphics card busy', fmt: pct, yMax: 100, refs: null,
      guide: 'High is normal while gaming: the graphics card is doing the work. It is not good or bad by itself.' },
    { key: 'ram', title: 'Memory (RAM) used', fmt: pct, yMax: 100, refs: [{ value: 85, label: 'Keep below 85%' }],
      guide: 'Lower is better. Above about 90% Windows starts swapping to the disk, which causes stutters.' },
    { key: 'gtemp', title: 'GPU temperature', fmt: v => isNum(v) ? `${Math.round(v)} °C` : '–', floor: 90, refs: [{ value: 83, label: 'Good below 83 °C' }],
      guide: 'Lower is better. Above about 85 °C graphics cards slow themselves down to cool off.' },
    { key: 'fps', title: 'FPS (frames per second)', fmt: v => isNum(v) ? `${Math.round(v)}` : '–', floor: 60,
      refs: () => (screenHz > 0 ? [{ value: screenHz, label: `Your screen: ${screenHz} Hz` }] : []),
      guide: 'Higher and steadier is better. Drops here are PC lag, not internet lag. Small squares mark frame stutters.', stutter: true },
  ];

  function pcSmallMultiples(host, raw, opts = {}) {
    const grid = h('div', { class: 'small-multiples' });
    host.append(grid);
    const charts = [];
    for (const def of pcChartDefs()) {
      if (opts.skipEmpty && !hasData(raw, def.key)) continue;
      const c = card(def.title, null, tableButton(() => ch));
      grid.append(c.el);
      const ch = new TimeChart(c.body, {
        series: [{ key: def.key, label: def.title, color: C.game }], legend: false, yFmt: def.fmt, axisFmt: def.fmt,
        yMax: def.yMax ?? null, floor: def.floor ?? 10, refs: def.refs, guide: def.guide, height: opts.height || 140, zoom: !!opts.zoom,
        markers: def.stutter ? { stutter: true } : {}, empty: def.key === 'fps' ? 'FPS is measured while a game is running.' : 'No data yet.',
      });
      ch.setData(raw);
      charts.push(ch);
    }
    return charts;
  }

  const CAUSE_COLORS = { net: '#338ced', pc: '#e76624', both: '#00a888' };
  function causeCard(cause, title) {
    const c = card(title || 'What caused the lag?', 'Every laggy second, sorted into network or PC');
    const total = cause.net + cause.pc + cause.both;
    c.body.append(h('div', { class: 'cause-verdict' }, cause.verdict), h('p', { class: 'muted', style: 'margin-top:4px' }, cause.detail || ''));
    if (total > 0) {
      const bar = h('div', { class: 'segbar', role: 'img', 'aria-label': `Network ${cause.net}, PC ${cause.pc}, both ${cause.both}` });
      for (const [k, label] of [['net', 'Network'], ['pc', 'PC'], ['both', 'Both']]) {
        const n = cause[k];
        if (!n) continue;
        const share = n / total;
        bar.append(h('div', { style: `flex:${n} 1 0;background:${CAUSE_COLORS[k]}`, title: `${label}: ${n} s (${Math.round(share * 100)}%)` }, share > 0.12 ? `${Math.round(share * 100)}%` : ''));
      }
      c.body.append(bar, h('div', { class: 'cause-legend' },
        h('span', {}, h('i', { style: `background:${CAUSE_COLORS.net}` }), `Network: ${cause.net} s (freezes, lost or slow pings)`),
        h('span', {}, h('i', { style: `background:${CAUSE_COLORS.pc}` }), `PC: ${cause.pc} s (stutters, FPS drops, hitches)`),
        h('span', {}, h('i', { style: `background:${CAUSE_COLORS.both}` }), `Both at once: ${cause.both} s`)));
    }
    return c.el;
  }

  function pcFacts(d) {
    const pc = d.pc || {};
    const f = [];
    if (pc.cpuName) f.push(h('span', { class: 'pill' }, icon('cpu'), h('b', {}, pc.cpuName.replace(/ with Radeon Graphics| Processor/g, '')), pc.cores ? ` · ${pc.cores} threads` : ''));
    if (pc.gpuName) f.push(h('span', { class: 'pill' }, h('b', {}, pc.gpuName), isNum(pc.gpuMemTotal) ? ` · ${(pc.gpuMemTotal / 1024).toFixed(0)} GB` : ''));
    if (isNum(pc.ramTotal)) f.push(h('span', { class: 'pill' }, 'RAM ', h('b', {}, `${Math.round(pc.ramTotal)} GB`)));
    if (pc.refresh) f.push(h('span', { class: 'pill' }, 'Screen ', h('b', {}, `${pc.refresh} Hz`)));
    if (pc.power === 1) f.push(h('span', { class: 'pill' }, h('b', {}, 'Plugged in'), pc.battery ? ` · battery ${pc.battery}%` : ''));
    if (pc.power === 2) f.push(h('span', { class: 'pill' }, h('b', {}, `On battery ${pc.battery}%`), pc.saver ? ' · battery saver' : ''));
    return f;
  }

  function renderPcHero(el, d) {
    const ps = d.pcStatus || { grade: -1, headline: 'No PC data yet', reason: '' };
    const st = statusOf(ps.grade);
    el.className = `card hero ${st}`;
    const pc = d.pc || {};
    clear(el).append(
      h('div', { class: 'orb' }, icon(st)),
      h('div', {}, h('h1', {}, ps.headline), h('p', { class: 'reason' }, ps.reason), h('div', { class: 'facts' }, pcFacts(d))),
      h('div', { class: 'figure' },
        h('div', { class: 'value' }, isNum(pc.cpu) ? String(Math.round(pc.cpu)) : '–', h('small', {}, '%')),
        h('div', { class: 'label' }, 'CPU load now')));
  }

  function renderFrames(el, d) {
    const pc = d.pc || {};
    clear(el);
    const head = h('div', { class: 'card-head' }, h('div', {}, h('h3', {}, 'Frames (FPS)'),
      h('div', { class: 'sub' }, 'Measured from the game\'s own frame events, the same way PresentMon and FrameView do it')));
    el.append(head);
    if (d.mode === 'light') { el.append(h('p', { class: 'muted' }, 'FPS is off in Light mode. Switch to Standard in Settings (or the tray menu) to measure it.')); return; }
    if (d.etw !== 'on') { el.append(h('p', { class: 'muted' }, 'FPS needs full access (administrator rights).')); return; }
    if (!pc.framesOn) { el.append(h('p', { class: 'muted' }, 'FPS is measured while a game is running' + (d.mode === 'detailed' ? ' or any app is full screen.' : '.'))); return; }
    if (pc.frameNote) { el.append(h('p', { class: 'muted' }, pc.frameNote)); return; }
    const vs = pc.vsync === 2 ? 'VSync on: no tearing' : pc.vsync === 1 ? (pc.refresh && isNum(pc.fps) && pc.fps > pc.refresh + 3 ? `VSync off: tearing likely (FPS above ${pc.refresh} Hz)` : 'VSync off: tearing possible') : 'VSync: unknown';
    const stat = (v, k) => h('div', {}, h('div', { class: 'v' }, v), h('div', { class: 'k' }, k));
    el.append(h('div', { class: 'game' },
      h('div', {}, h('div', { class: 'hero', style: 'padding:0;grid-template-columns:auto' },
        h('div', { class: 'figure', style: 'text-align:left' }, h('div', { class: 'value' }, isNum(pc.fps) ? String(Math.round(pc.fps)) : '–', h('small', {}, 'FPS')),
          h('div', { class: 'label' }, d.game ? d.game.name : 'Full-screen app'))),
        h('p', { class: 'small muted', style: 'margin-top:8px' }, vs)),
      h('div', { class: 'stats', style: 'grid-template-columns:repeat(3,auto)' },
        stat(isNum(pc.ftAvg) ? `${pc.ftAvg.toFixed(1)} ms` : '–', 'Frame time'),
        stat(isNum(pc.ftMax) ? `${Math.round(pc.ftMax)} ms` : '–', 'Slowest frame'),
        stat(pc.refresh ? `${pc.refresh} Hz` : '–', 'Your screen'))));
  }

  function pcStripCard(d) {
    const pc = d.pc;
    const c = card('PC right now', 'So you can tell PC lag apart from internet lag',
      h('button', { class: 'btn small ghost', type: 'button', onclick: () => go('pc') }, icon('cpu'), 'PC details'));
    if (!pc) { c.body.append(h('p', { class: 'muted' }, 'Collecting PC readings…')); return c.el; }
    const metric = k => (d.pcMetrics || []).find(m => m.key === k);
    const cell = (k, label, value) => {
      const m = metric(k);
      return h('div', { class: 'cell' }, h('div', { class: 'k' }, label), h('div', { class: 'v' }, value), m ? chip(m.grade) : h('span'));
    };
    const cells = [cell('cpu', 'CPU', pct(pc.cpu)), cell('gpu', 'Graphics card', pct(pc.gpu)), cell('ram', 'Memory', pct(pc.ram))];
    if (isNum(pc.gpuTemp)) cells.push(cell('gpuTemp', 'GPU temperature', `${Math.round(pc.gpuTemp)} °C`));
    if (pc.framesOn && isNum(pc.fps)) cells.push(cell('fps', 'FPS', String(Math.round(pc.fps))));
    if (pc.power === 2) cells.push(h('div', { class: 'cell' }, h('div', { class: 'k' }, 'Power'), h('div', { class: 'v' }, 'Battery'), chip(3, `${pc.battery}% left`)));
    c.body.append(h('div', { class: 'pcstrip' }, cells));
    return c.el;
  }

  // ================================================================ page: PC
  function pagePc(root) {
    root.append(pageHead('PC', 'Processor, memory, graphics card and FPS, so you can tell PC lag apart from internet lag.'));
    const heroEl = h('section', { class: 'card hero na' });
    const framesEl = h('section', { class: 'card' });
    const tiles = tileGrid();
    const smHost = h('div');
    const appsCard = card('Apps using the processor now', 'All processes of an app added together');
    const meCard = card('LagLens itself', 'What this app costs your PC');
    root.append(heroEl, framesEl, h('div', { class: 'section-title' }, h('h2', {}, 'Right now (last 2 minutes)')), tiles.el,
      h('div', { class: 'section-title' }, h('h2', {}, 'Last 5 minutes')), smHost, h('div', { class: 'grid cols-2' }, appsCard.el, meCard.el));
    let raw = null, charts = [];
    api('live.series', { seconds: 300 }).then(r => { raw = r; charts = pcSmallMultiples(smHost, raw, { height: 140 }); }).catch(showError);
    const onLive = d => {
      if (d.pc && d.pc.refresh) screenHz = d.pc.refresh;
      renderPcHero(heroEl, d);
      renderFrames(framesEl, d);
      tiles.update(d.pcMetrics);
      if (raw && raw.t && d.p && charts.length && (!raw.t.length || d.p.t > raw.t[raw.t.length - 1])) {
        charts[0].push(d.p, 300);
        for (const c of charts.slice(1)) c.setData(raw);
      }
      clear(appsCard.body);
      const top = d.pc && d.pc.top;
      if (!top || !top.length) appsCard.body.append(h('p', { class: 'muted' }, d.mode === 'light' ? 'The app list is updated every 5 s in Light mode.' : 'Collecting…'));
      else appsCard.body.append(table([
        { label: 'App', get: a => a.app },
        { label: 'CPU', r: true, get: a => `${a.cpu.toFixed(1)}%` },
        { label: 'Memory', r: true, get: a => `${Math.round(a.ram)} MB` },
      ], top));
      clear(meCard.body);
      const u = d.usage || {};
      meCard.body.append(h('div', { class: 'kv' },
        h('span', { class: 'k' }, 'Recorder (always on)'), h('span', {}, h('b', {}, isNum(u.ram) ? `${Math.round(u.ram)} MB` : '–'), isNum(u.cpu) ? ` · ${u.cpu.toFixed(1)}% CPU` : ''),
        h('span', { class: 'k' }, 'This window'), h('span', {}, h('b', {}, isNum(u.dash) ? `${Math.round(u.dash)} MB` : '–'), ' · freed when you close it'),
        h('span', { class: 'k' }, 'Mode'), h('span', {}, h('b', {}, { light: 'Light', standard: 'Standard', detailed: 'Detailed' }[d.mode] || d.mode), ' · change it in Settings or the tray menu')),
        h('p', { class: 'small muted', style: 'margin-top:10px' }, 'The recorder only stores numbers. All the charts live in this window, which uses no graphics card time and is removed from memory when you close it.'));
    };
    liveSubs.add(onLive);
    if (lastLive) onLive(lastLive);
    onCleanup(() => { liveSubs.delete(onLive); charts.forEach(c => c.destroy()); });
  }

  // ================================================================ page: Keyboard and mouse
  function pageInput(root) {
    root.append(pageHead('Keyboard and mouse', 'How much delay your keyboard, mouse and controller add, and whether they work properly.',
      h('button', { class: 'btn', type: 'button', onclick: e => { e.currentTarget.blur(); resetZone(); api('input.reset').then(poll).catch(showError); } }, icon('refresh'), 'Start over')));
    const note = h('div');
    const zone = h('div', { class: 'zone' });
    const trail = h('canvas', { class: 'zone-trail' });
    const zNow = h('b', { class: 'zone-num' }, '0');
    const zHint = h('div', { class: 'zone-hint' }, 'Move the mouse in fast circles in here');
    const zAvg = h('b', {}, '–'), zMax = h('b', {}, '–'), zCount = h('b', {}, '0');
    zone.append(trail, h('div', { class: 'zone-mid' }, zNow, h('div', { class: 'muted' }, 'reports per second (Hz)'), zHint));
    const pad = h('section', { class: 'card pad' },
      h('div', { class: 'pad-title' }, 'Mouse test area'),
      zone,
      h('div', { class: 'zone-stats' }, h('span', {}, 'Average ', zAvg), h('span', {}, 'Highest ', zMax), h('span', {}, 'Reports ', zCount)),
      h('p', { class: 'muted' }, 'Circle fast for 5 seconds and click a few times. Then press at least 20 keys to test the keyboard. For a controller, move both sticks in circles.'),
      h('p', { class: 'small faint', style: 'margin-top:6px' }, 'Only movement inside the box counts. LagLens never keeps which key you pressed, and it listens only while this page is open and no game is running.'));
    const devHost = h('div', { class: 'stack' });
    const chartCard = card('Mouse reports per second', 'The fastest moment of each second', tableButton(() => chart));
    const chart = new TimeChart(chartCard.body, {
      series: [{ key: 'rate', label: 'Reports per second', color: C.game }], legend: false, yFmt: v => `${Math.round(v)} per second`, axisFmt: v => String(Math.round(v)),
      floor: 140, height: 170, empty: 'Move the mouse in fast circles.', guide: 'Higher and steadier is better. It drops when you move slowly or stop; that is normal.',
    });
    const cmp = card('Is my keyboard slower than my mouse?', 'The delay inside a device (switch, electronics, wireless) can only be seen by comparing two devices');
    const chainCard = card('From press to screen in your last game', 'Estimate: which part of the delay is the device, the game and the screen');
    const setCard = card('Windows settings and sound');
    const oldCard = card('Earlier results', 'Saved each time you leave this page after a test');
    root.append(note, pad, devHost, chartCard.el, cmp.el, chainCard.el, setCard.el, oldCard.el);

    // Keys pressed for the test must not scroll the page or press buttons.
    const eat = e => { if (e.key !== 'Tab' && !(e.target instanceof HTMLSelectElement) && !(e.target instanceof HTMLButtonElement && (e.key === 'Enter' || e.key === ' ') && e.target.matches(':focus-visible'))) e.preventDefault(); };
    window.addEventListener('keydown', eat);
    onCleanup(() => window.removeEventListener('keydown', eat));

    // The mouse is timed here, from the browser's own events, like polling rate websites do. Raw input in LagLens.exe can't do it:
    // Windows 11 limits it to 125 reports per second while the page's process has the focus.
    const WIN = 250, PAUSE = 20;
    let seg = [], rates = [], total = 0, lastT = 0, lastX = 0, lastY = 0, sendT = [], sendM = [], pts = [];
    const onRaw = e => {
      if (e.pointerType !== 'mouse') return;
      const list = e.getCoalescedEvents ? e.getCoalescedEvents() : [];
      const box = zone.getBoundingClientRect();
      for (const x of list.length ? list : [e]) {
        const t = x.timeStamp, mag = Math.abs(x.screenX - lastX) + Math.abs(x.screenY - lastY);
        lastX = x.screenX; lastY = x.screenY;
        if (t < lastT) continue;
        if (t - lastT > PAUSE) seg = [];
        lastT = t;
        total++;
        seg.push(t);
        if (seg.length > 1 && t - seg[0] >= WIN) {
          rates.push((seg.length - 1) * 1000 / (t - seg[0]));
          if (rates.length > 400) rates.shift();
          seg = [t];
        }
        sendT.push(t); sendM.push(Math.round(mag));
      }
      pts.push([e.clientX - box.left, e.clientY - box.top, e.timeStamp]);
    };
    const resetZone = () => { seg = []; rates = []; total = 0; };
    zone.addEventListener('onpointerrawupdate' in window ? 'pointerrawupdate' : 'pointermove', onRaw);
    const zoneTimer = setInterval(() => {
      if (sendT.length) { api('input.motion', { t: sendT, m: sendM }).catch(() => { }); sendT = []; sendM = []; }
      const moving = performance.now() - lastT < 300;
      zNow.textContent = moving && rates.length ? String(Math.round(rates.at(-1))) : '0';
      zAvg.textContent = rates.length ? `${Math.round(rates.reduce((a, b) => a + b, 0) / rates.length)} Hz` : '–';
      zMax.textContent = rates.length ? `${Math.round(Math.max(...rates))} Hz` : '–';
      zCount.textContent = total.toLocaleString('en');
      zHint.textContent = moving ? 'Keep going, fast circles' : rates.length >= 8 ? 'Done. The verdict is below.' : 'Move the mouse in fast circles in here';
      // fading trail of the last 0.6 s
      const now = performance.now(), w = zone.clientWidth, ht = zone.clientHeight, g = trail.getContext('2d');
      if (trail.width !== w || trail.height !== ht) { trail.width = w; trail.height = ht; }
      if (pts.length || trail.dataset.dirty) {
        pts = pts.filter(p => now - p[2] < 600);
        g.clearRect(0, 0, w, ht);
        g.fillStyle = 'rgba(56, 208, 255, 0.45)';
        for (const p of pts) g.fillRect(p[0] - 1, p[1] - 1, 2, 2);
        trail.dataset.dirty = pts.length ? '1' : '';
      }
    }, 100);
    onCleanup(() => clearInterval(zoneTimer));

    const devs = new Map();
    const LINK_NOTE = {
      Bluetooth: 'Bluetooth: Windows can\'t read its polling time. Bluetooth usually adds more delay than a cable or a USB dongle.',
      'Built-in': 'Built into the laptop: it has no USB polling, so its wait can\'t be read.',
      Unknown: 'Windows gives no connection details for this device.',
    };
    function renderDevice(d) {
      let it = devs.get(d.key);
      if (!it) {
        const tiles = tileGrid();
        it = { tiles, dot: h('span', { class: 'dev-dot' }), title: h('h3'), pills: h('div', { class: 'row-actions' }), none: h('p', { class: 'small muted' }) };
        it.el = h('section', { class: 'dev' }, h('div', { class: 'card-head' }, h('div', { class: 'dev-title' }, it.dot, it.title), it.pills), it.none, tiles.el);
        devs.set(d.key, it);
      }
      it.dot.classList.toggle('on', d.active);
      it.title.textContent = d.name;
      const kind = { keyboard: 'Keyboard', mouse: 'Mouse', touchpad: 'Touchpad', controller: 'Controller', other: 'Other' }[d.kind];
      clear(it.pills).append(h('span', { class: 'pill' }, kind), d.link !== 'Software' ? h('span', { class: 'pill' }, d.link) : '',
        d.presses ? h('span', { class: 'pill' }, h('b', {}, String(d.presses)), (d.kind === 'keyboard' ? 'press' : 'click') + (d.presses === 1 ? '' : d.kind === 'keyboard' ? 'es' : 's')) : '');
      const hasWait = d.metrics.some(m => m.key.endsWith('wait'));
      it.none.textContent = d.link === 'Software' ? 'Input made by a program (macro, remote control), not by a device.' : hasWait ? '' : LINK_NOTE[d.link] || 'This device doesn\'t say how often it is polled.';
      it.none.hidden = !it.none.textContent;
      it.tiles.update(d.metrics);
      return it.el;
    }

    let order = '';
    function renderDevices(list) {
      const els = list.map(renderDevice), o = list.map(d => d.key).join();
      if (o !== order) { order = o; clear(devHost).append(...els); }
    }

    const cmpText = h('div', { class: 'cause-verdict' });
    const cmpBtn = h('button', { class: 'btn primary', type: 'button' }, 'Start comparison');
    let comparing = false;
    cmpBtn.addEventListener('click', () => {
      comparing = !comparing;
      cmpBtn.blur();
      api('input.compare', { value: comparing }).then(poll).then(loadOld).catch(showError);
    });
    cmp.body.append(
      h('ol', { class: 'steps' },
        h('li', {}, 'Press Start comparison, then move the pointer over the mouse test area.'),
        h('li', {}, 'Lay the mouse on the keyboard so that its left button rests on a key, for example Space.'),
        h('li', {}, 'Push them down together with one finger, 15 times or more. One push must trigger both.')),
      h('div', { class: 'row-actions', style: 'margin:12px 0' }, cmpBtn), cmpText,
      h('p', { class: 'small faint', style: 'margin-top:6px' }, 'The result includes how evenly you push, so it is good for spotting differences of 5 ms or more. To compare two keyboards, run it once with each.'));

    function renderCompare(c) {
      comparing = !!c;
      cmpBtn.textContent = c ? 'Stop and save' : 'Start comparison';
      cmpBtn.classList.toggle('primary', !c);
      cmpText.textContent = c ? c.text : '';
      cmpText.hidden = !c;
    }

    function renderChain(c) {
      clear(chainCard.body);
      if (!c || !c.rows.length) { chainCard.body.append(h('p', { class: 'muted' }, 'Play a game with LagLens running in Standard mode first: this needs its FPS.')); return; }
      chainCard.body.append(table([
        { label: 'Device', get: r => h('b', {}, r.name) },
        { label: 'Waiting for the PC to ask', r: true, get: r => fmtMs(r.wait) },
        { label: 'Game making the picture', r: true, get: r => fmtMs(r.frames) },
        { label: 'Screen drawing it', r: true, get: r => fmtMs(r.screen) },
        { label: 'Total', r: true, get: r => h('b', {}, `about ${r.typical} ms`) },
        { label: 'Likely range', r: true, get: r => `${r.low}–${r.high} ms` },
      ], c.rows), h('p', { class: 'small muted', style: 'margin-top:10px' },
        `Worked out from ${c.game} at ${c.fps} FPS${c.hz ? ` and your ${c.hz} Hz screen` : ''}, not measured. Not included, because software can't see it: the delay inside the device and the screen's own processing.`));
    }

    function renderSettings(d) {
      const a = d.audio;
      clear(setCard.body).append(table([
        { label: 'What', get: r => r[0] }, { label: 'Yours', get: r => h('b', {}, r[1]) }, { label: 'Should be', get: r => r[2] },
        { label: 'Verdict', get: r => chip(r[3]) }, { label: 'Notes', get: r => h('span', { class: 'muted' }, r[4]) },
      ], [
        ['Filter Keys', d.filterKeys ? 'On' : 'Off', 'Off', d.filterKeys ? 4 : 0, d.filterKeys ? `Windows holds back key presses${d.filterMs ? ` by up to ${d.filterMs} ms` : ''}. Turn it off in Settings → Accessibility → Keyboard.` : 'Windows passes key presses on immediately.'],
        ['Enhance pointer precision', d.accel ? 'On' : 'Off', 'Off for shooters', d.accel ? 2 : 0, d.accel ? 'Mouse acceleration: the same hand movement moves a different distance depending on speed. It adds no delay, and games with raw input ignore it.' : 'No mouse acceleration.'],
        ...(a ? [['Sound output', a.name, 'Cable or USB dongle', a.bluetooth ? 3 : 5, a.bluetooth ? 'Bluetooth sound is typically 100 to 250 ms late (usual figure, not measured here). Use the USB dongle or a cable for games.' : 'Not Bluetooth, so no Bluetooth sound delay.']] : []),
      ]));
    }

    async function loadOld() {
      const list = await api('input.tests');
      clear(oldCard.body);
      if (!list.length) { oldCard.body.append(h('p', { class: 'muted' }, 'No saved results yet.')); return; }
      oldCard.body.append(table([
        { label: 'When', get: x => h('span', { class: 'nowrap' }, ago(x.ts)) }, { label: 'Device', get: x => x.name },
        { label: 'Results', get: x => (x.results || []).map(m => h('div', {}, `${m.title}: `, h('b', {}, m.text), m.grade >= 0 && m.grade <= 4 ? h('span', { class: 'muted' }, ` (${GRADE[m.grade]})`) : null)) },
      ], list));
    }

    let busy = false, setKey = '', chainKey = '', chartKey = '';
    async function poll() {
      if (busy || document.hidden) return;
      busy = true;
      try {
        const d = await api('input.live');
        if (app.page !== 'input') return;
        clear(note);
        if (d.game) note.append(h('div', { class: 'banner info' }, icon('info'), h('div', { class: 'grow' }, h('b', {}, 'Paused while a game is running. '), 'LagLens doesn\'t listen to the keyboard or mouse during games. Close the game to test.')));
        else if (d.error) note.append(h('div', { class: 'banner' }, icon('warn'), h('div', { class: 'grow' }, d.error)));
        pad.classList.toggle('off', !d.listening);
        cmpBtn.disabled = !d.listening;
        renderDevices(d.devices);
        const ck = d.chart ? `${d.chart.t.length}|${d.chart.t.at(-1)}|${d.chart.rate.at(-1)}` : '';
        if (ck !== chartKey || !ck) { chartKey = ck; if (ck || !chart.raw) chart.setData(d.chart || { t: [] }); }
        renderCompare(d.compare);
        const k1 = JSON.stringify([d.accel, d.filterKeys, d.filterMs, d.audio]), k2 = JSON.stringify(d.chain);
        if (k1 !== setKey) { setKey = k1; renderSettings(d); }
        if (k2 !== chainKey) { chainKey = k2; renderChain(d.chain); }
      } finally { busy = false; }
    }
    poll().catch(showError);
    loadOld().catch(showError);
    const timer = setInterval(() => poll().catch(showError), 500);
    onCleanup(() => { clearInterval(timer); chart.destroy(); });
  }

  // ================================================================ welcome
  function showWelcome() {
    const o = $('#overlay');
    const btn = h('button', { class: 'btn primary', type: 'button', style: 'justify-self:start' }, 'Start');
    btn.addEventListener('click', () => { o.hidden = true; api('welcome.done').catch(() => { }); });
    clear(o).append(h('div', { class: 'box' },
      h('h1', {}, 'Welcome to LagLens'),
      h('ul', {},
        h('li', {}, h('b', {}, 'Always watching, quietly. '), 'LagLens lives in the tray and checks your connection every second: your router, your internet, and the server of any game you play. It keeps working when the internet is down, so you can see exactly when and why it dropped.'),
        h('li', {}, h('b', {}, 'Safe with anti-cheat. '), 'It only uses network statistics Windows already collects. It never touches the game, injects nothing, installs no driver and draws no overlay.'),
        h('li', {}, h('b', {}, 'Plain answers. '), 'Every number says what it should be and whether yours is good or bad. When a game felt laggy, open the session and read what LagLens found.'),
        h('li', {}, h('b', {}, 'Ask an AI. '), 'The AI report page makes one file you can give to ChatGPT, Claude or Gemini for a second opinion.'),
        h('li', {}, h('b', {}, 'Your data stays here. '), 'Everything is stored on this PC. Optionally, server locations and your provider name are looked up online (you can turn this off in Settings).')),
      btn));
    o.hidden = false;
    btn.focus();
  }

  // ================================================================ start
  const pages = {
    overview: pageOverview, pc: pagePc, input: pageInput, sessions: pageSessions, history: pageHistory,
    apps: pageApps, report: pageReport, settings: pageSettings,
  };

  async function start() {
    buildNav();
    try {
      app.init = await api('init');
    } catch (e) {
      app.init = { version: '?', etw: 'off', elevated: false, question: '' };
      showError(e);
    }
    updateNavFoot();
    go((location.hash || '#overview').slice(1));
    if (app.init.welcome && !/[?&]nowelcome/.test(location.search)) showWelcome();
  }

  start();
})();

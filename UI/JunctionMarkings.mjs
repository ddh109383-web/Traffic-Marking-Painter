const React = window.React;
const { useState, useEffect, useRef, useMemo } = React;
const { bindValue, useValue, trigger } = window['cs2/api'];
const { FloatingButton, Tooltip } = window['cs2/ui'];

const state$ = bindValue('JunctionMarkings', 'state', '{}');
const strings$ = bindValue('JunctionMarkings', 'strings', '{}');
const pickHover$ = bindValue('JunctionMarkings', 'pickHover', '');
const areas$ = bindValue('JunctionMarkings', 'areas', '[]');
const exported$ = bindValue('JunctionMarkings', 'exported', '');
const parseJson = (raw, fallback) => { try { return JSON.parse(raw) || fallback; } catch { return fallback; } };
const WELCOME_VERSION = '0.3.0';

// CS2-TrafficToolbox localization engine:
// Source strings are Simplified Chinese; the game pushes { Locale, Table } for the active language.
// Every text child and title/aria-label/placeholder/tooltip/alt prop passes through tx() inside h():
// exact match -> " · " parts / templates -> {0}/{1} placeholder templates -> pass-through (road names).
let dict = {}, dictJson = '', templates = [], translated = new Map(), hasTable = false;
const cjk = /[\u3400-\u9fff\u3000-\u303f\uff00-\uffef]/;
function compileTemplate(k) {
  const order = [];
  const src = '^' + k.replace(/\{(\d+)\}|([.*+?^${}()|[\]\\])/g, (m, n, ch) => {
    if (n !== undefined) { order.push(+n); return '([\\s\\S]+?)'; }
    return '\\' + ch;
  }) + '$';
  return { k, re: new RegExp(src), order, lit: k.replace(/\{\d+\}/g, '').length, dot: k.includes(' · ') };
}
function setTable(json) {
  if (json === dictJson) return;
  dictJson = json;
  translated = new Map();
  try { dict = JSON.parse(json)?.Table || {}; } catch { dict = {}; }
  templates = Object.keys(dict)
    .filter(k => /\{\d+\}/.test(k) && dict[k])
    .map(compileTemplate)
    .sort((a, b) => b.lit - a.lit);
  hasTable = Object.keys(dict).length > 0;
}
function readStrings() { setTable(useValue(strings$) || '{}'); }
function fill(text, args) { return text.replace(/\{(\d+)\}/g, (m, i) => args[+i] ?? ''); }
function tx(s) {
  if (typeof s !== 'string' || !s || !hasTable || !cjk.test(s)) return s;
  const hit = translated.get(s);
  if (hit !== undefined) return hit;
  let r = dict[s] || undefined;
  const tryTemplates = dotOnly => {
    for (const tp of templates) {
      if (dotOnly && !tp.dot) continue;
      const m = tp.re.exec(s);
      if (m) {
        const args = [];
        tp.order.forEach((n, i) => { args[n] = tx(m[i + 1]); });
        return fill(dict[tp.k], args);
      }
    }
    return undefined;
  };
  if (r === undefined && s.includes(' · ')) {
    r = tryTemplates(true);
    if (r === undefined) r = s.split(' · ').map(tx).join(' · ');
  }
  if (r === undefined) r = tryTemplates(false);
  if (r === undefined) r = s;
  if (translated.size > 4000) translated = new Map();
  translated.set(s, r);
  return r;
}
const createElement = React.createElement;
const textProps = ['title', 'aria-label', 'placeholder', 'tooltip', 'alt'];
function h(type, props, ...children) {
  if (hasTable) {
    if (props) {
      let cloned = null;
      for (const k of textProps) {
        if (typeof props[k] === 'string' && cjk.test(props[k])) {
          if (!cloned) cloned = { ...props };
          cloned[k] = tx(props[k]);
        }
      }
      if (cloned) props = cloned;
    }
    for (let i = 0; i < children.length; i++) {
      if (typeof children[i] === 'string') children[i] = tx(children[i]);
    }
  }
  return createElement(type, props, ...children);
}
const ICON_SRC = 'coui://junctionmarkings/JunctionMarkings.svg';

const COLORS = [
  { id: 0, label: '白', hex: '#E6E6E2' },
  { id: 1, label: '黄', hex: '#F0B814' },
  { id: 2, label: '砖红', hex: '#B84237' },
  { id: 3, label: '绿(公交)', hex: '#2E854A' },
  { id: 4, label: '深蓝', hex: '#2B68C4' },
  { id: 5, label: '沥青灰', hex: '#3D4247' },
  { id: 8, label: '湾岸蓝', hex: '#38A5E0', shuto: true },
  { id: 9, label: '珊瑚红', hex: '#DF5E68', shuto: true },
  { id: 10, label: '砖橙', hex: '#C86438', shuto: true },
  { id: 11, label: '翠绿', hex: '#35A86E', shuto: true },
  { id: 12, label: '首都紫', hex: '#8860C8', shuto: true },
  { id: 13, label: '暖橙', hex: '#E69820', shuto: true }
];

const SHUTO_PRESETS = [
  { id: 'wangan_blue', label: '湾岸蓝块' },
  { id: 'shuto_coral', label: '珊瑚红块' },
  { id: 'terracotta_chevron', label: '砖橙白边>' },
  { id: 'shoulder_hatch', label: '斜纹路肩' },
  { id: 'blue_band', label: '蓝整车道' },
  { id: 'red_band', label: '红合流带' },
  { id: 'fishbone', label: '减速鱼骨' },
  { id: 'rumble_yellow', label: '黄震荡条' }
];

const LINE_CATS = [
  {
    id: 'along', tone: 'peach', label: '纵向标线',
    items: [
      { id: 1, label: '单实线' },
      { id: 2, label: '单虚线' },
      { id: 3, label: '双实线' },
      { id: 4, label: '双虚线' },
      { id: 5, label: '实虚线' },
      { id: 7, label: '粗虚线' }
    ]
  },
  {
    id: 'across', tone: 'lemon', label: '横向标线',
    items: [
      { id: 11, label: '停止线' },
      { id: 20, label: '停车让行线' },
      { id: 21, label: '减速让行线' },
      { id: 9, label: '人行横道' },
      { id: 10, label: '非机动横道' },
      { id: 8, label: '鲨鱼齿让行' }
    ]
  },
  {
    id: 'shuto', tone: 'lime', label: '车道标线',
    items: [
      { id: 13, label: '双边彩块带' },
      { id: 14, label: '彩底白边 >' },
      { id: 19, label: '斜纹路肩带' },
      { id: 15, label: '整车道色带' },
      { id: 16, label: '单边彩块线' },
      { id: 17, label: '纵向减速齿' },
      { id: 18, label: '横向震荡条' }
    ]
  },
  {
    id: 'curb', tone: 'mint', label: '立体标线',
    items: [
      { id: 12, label: '3D 矮路缘' },
      { id: 0, label: '留空此分段', segOnly: true }
    ]
  }
];

const LINE_KIND_NAMES = {
  0: '空白', 1: '单实线', 2: '单虚线', 3: '双实线', 4: '双虚线',
  5: '实虚线', 6: '虚实线', 7: '粗虚线', 8: '鲨鱼齿', 9: '人行横道',
  10: '非机动横道', 11: '停止线', 12: '3D 矮路缘',
  13: '首都高双边彩块', 14: '彩底白边 >', 15: '整车道纯色带',
  16: '单边彩块线', 17: '纵向减速锯齿', 18: '横向震荡条', 19: '斜纹路肩带',
  20: '停车让行线', 21: '减速让行线'
};

const FILL_TYPES = [
  { id: 1, tone: 'peach', label: '斜纹导流' },
  { id: 2, tone: 'lemon', label: 'V型导流' },
  { id: 0, tone: 'mint', label: '纯色铺装' },
  { id: 3, tone: 'lime', label: '网格禁停' }
];

const FILL_KIND_NAMES = { 0: '纯色铺装', 1: '斜纹导流', 2: 'V型导流', 3: '网格禁停' };

const SYMBOL_CATS = [
  {
    id: 'std', tone: 'peach', label: '常规箭头',
    items: [
      { id: 0, label: '直行' },
      { id: 1, label: '左转' },
      { id: 2, label: '右转' },
      { id: 3, label: '直左' },
      { id: 4, label: '直右' },
      { id: 6, label: '掉头' },
      { id: 17, label: '左斜出 45°' },
      { id: 16, label: '右斜出 45°' },
      { id: 19, label: '直+左斜' },
      { id: 18, label: '直+右斜' }
    ]
  },
  {
    id: 'rb', tone: 'mint', label: '环岛与日式标志',
    items: [
      { id: 13, label: '菱形预告 ◇' },
      { id: 14, label: '单枚 > 箭头' },
      { id: 15, label: '徐行双三角' },
      { id: 11, label: '倒三角让行' },
      { id: 9, label: '环岛直' },
      { id: 10, label: '环岛左' },
      { id: 7, label: '左合流' },
      { id: 8, label: '右合流' }
    ]
  },
  {
    id: 'text', tone: 'lemon', label: '路面文字',
    items: [
      { id: 12, label: '矢量文字' }
    ]
  }
];

const SYMBOL_KIND_NAMES = {
  0: '直行', 1: '左转', 2: '右转', 3: '直左', 4: '直右', 5: '左右',
  6: '掉头', 7: '左合流', 8: '右合流', 9: '环岛直', 10: '环岛左',
  11: '倒三角让行', 12: '矢量文字', 13: '菱形预告 ◇', 14: '单枚 > 箭头', 15: '徐行双三角',
  16: '右斜出 45°', 17: '左斜出 45°', 18: '直+右斜', 19: '直+左斜'
};

function colorHex(id) {
  const c = COLORS.find(x => x.id === id);
  return c ? c.hex : '#E6E6E2';
}

function readStorage(key, fallback) {
  try {
    const v = window.localStorage.getItem(key);
    return v == null ? fallback : v;
  } catch { return fallback; }
}

function writeStorage(key, val) {
  try { window.localStorage.setItem(key, val); } catch {}
}

function readTheme() {
  return readStorage('jm.theme', 'vanilla') === 'candy' ? 'candy' : 'vanilla';
}

function clampPosition(x, y, width, height, viewWidth, viewHeight) {
  return {
    x: Math.max(12, Math.min(x, viewWidth - width - 12)),
    y: Math.max(12, Math.min(y, viewHeight - height - 12))
  };
}

function measureDock() {
  const vh = window.innerHeight || 1080;
  const vw = window.innerWidth || 1920;
  let rem = 1;
  try { rem = parseFloat(getComputedStyle(document.documentElement).fontSize) || 1; } catch {}
  let top = 0, bottom = 0;
  try {
    if (document.elementFromPoint) {
      for (const x of [vw - 24, vw - 70, vw - 120]) {
        for (let el = document.elementFromPoint(x, Math.round(vh * 0.025)); el && el !== document.body; el = el.parentElement) {
          if (String(el.className || '').indexOf('jm-') >= 0) break;
          const r = el.getBoundingClientRect();
          if (r.top >= 0 && r.top < vh * 0.1 && r.height > vh * 0.015 && r.height < vh * 0.15)
            top = Math.max(top, r.bottom);
        }
      }
      let bel = document.elementFromPoint(vw / 2, vh - 4);
      for (; bel && bel !== document.body; bel = bel.parentElement) {
        if (String(bel.className || '').indexOf('jm-') >= 0) break;
        const r = bel.getBoundingClientRect();
        if (r.top > vh * 0.6 && r.width > vw * 0.25) bottom = r.top;
      }
    }
  } catch {}
  if (!(top > vh * 0.02)) top = Math.max(60 * rem, vh * 0.055);
  if (!(bottom > top + 240)) bottom = vh - 110 * rem;
  return { top: Math.round(top + 8), bottom: Math.round(bottom - 8) };
}

const STYLES = `
/* =====================================================================
   Traffic Marking Painter v0.3.0 — IMT-Inspired Compact Studio
   Dual Theme: Candy Lavender + Obsidian Telemetry (.jm-theme-vanilla)
   100% Cohtml / Gameface-safe flex layout in rem units.
   ===================================================================== */
.jm-root{position:fixed;left:0;top:0;width:100vw;height:100vh;pointer-events:none;z-index:20}
.jm-shell{position:fixed;display:flex;flex-direction:column;width:468rem;max-width:calc(100vw - 24px);box-sizing:border-box;padding:10rem;background:#9a7fe6;color:#2e2550;border:1rem solid #8a6fd8;border-radius:14rem;font-family:var(--fontFamily);font-size:13rem;pointer-events:auto;box-shadow:0 8rem 26rem rgba(24,16,52,0.46)}
.jm-shell button{font-family:var(--fontFamily);cursor:pointer;box-sizing:border-box}
.jm-header{display:flex;align-items:center;justify-content:space-between;flex-shrink:0;margin-bottom:8rem;cursor:move}
.jm-brand{display:flex;align-items:center}
.jm-brand-icon{display:flex;align-items:center;justify-content:center;width:28rem;height:28rem;border-radius:7rem;background:#1A212B;margin-right:8rem;flex-shrink:0}
.jm-brand-icon img{width:22rem;height:22rem}
.jm-brand-title{font-size:15rem;font-weight:700;color:#2e2550}
.jm-ver{margin-left:6rem;padding:1rem 6rem;border-radius:999rem;background:rgba(255,255,255,0.28);color:#2e2550;font-size:10rem;font-weight:700}
.jm-header-right{display:flex;align-items:center}
.jm-hdr-btn{display:flex;align-items:center;justify-content:center;width:25rem;height:25rem;margin-left:4rem;padding:0;border:0;border-radius:7rem;background:#efe9fb;color:#2e2550;font-size:14rem;font-weight:700}
.jm-hdr-btn:hover{background:#ffffff}
.jm-hdr-btn:disabled{opacity:.38;cursor:default}
.jm-hdr-btn[aria-pressed="true"]{background:#7a5fd6;color:#ffffff}
.jm-themeswitch{display:flex;margin-left:6rem;padding:2rem;border-radius:999rem;background:#7f63d4}
.jm-themeswitch button{display:flex;align-items:center;padding:3rem 8rem;border:0;border-radius:999rem;background:transparent;color:#ffffff!important;font-size:11rem}
.jm-themeswitch button[aria-pressed="true"]{background:#fdfcff;color:#2e2550!important;font-weight:600}
.jm-themeswitch i{width:9rem;height:9rem;margin-right:4rem;border-radius:50%;border:1.5rem solid #ffffff;display:block}
.jm-themeswitch i[data-k="candy"]{background:#9a7fe6}
.jm-themeswitch i[data-k="vanilla"]{background:#0d121a;border-color:#22d3ee}

.jm-main{flex:1;min-width:0;min-height:0;overflow-y:auto;padding:10rem;background:#fdfcff;border-radius:11rem}

/* Pinned Junction Context Bar */
.jm-ctx{margin-bottom:8rem;padding:7rem 9rem;border:1rem solid #ddd5f3;border-radius:10rem;background:#f6f2fd}
.jm-ctx-top{display:flex;align-items:center;justify-content:space-between}
.jm-ctx-pick{flex:1;min-width:0;display:flex;align-items:center;padding:0;border:0;background:transparent;text-align:left;color:#2e2550}
.jm-ctx-dot{width:8rem;height:8rem;border-radius:50%;background:#7a5fd6;margin-right:6rem;flex-shrink:0}
.jm-ctx-name{font-size:13rem;font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.jm-ctx-chev{margin-left:4rem;font-size:11rem;color:#7a5fd6;flex-shrink:0}
.jm-ctx-actions{display:flex;align-items:center;flex-shrink:0;margin-left:6rem}
.jm-mini-btn{padding:3rem 7rem;margin-left:4rem;border:1rem solid #c9bdf0;border-radius:999rem;background:#ffffff;color:#4b33b0;font-size:11rem;font-weight:600;white-space:nowrap}
.jm-mini-btn:hover{background:#ece5fc}
.jm-mini-btn[aria-pressed="true"]{background:#7a5fd6;border-color:#7a5fd6;color:#ffffff}
.jm-ctx-sub{display:flex;align-items:center;justify-content:space-between;margin-top:5rem;padding-top:5rem;border-top:1rem solid rgba(122,95,214,0.16);font-size:11rem;color:#6c6290}
.jm-switcher{margin-top:6rem;padding-top:6rem;border-top:1rem solid rgba(122,95,214,0.2)}
.jm-switcher-list{max-height:175rem;overflow-y:auto;margin-top:5rem}

/* Top 4-Tab Bar (IMT Workspaces) */
.jm-tabs{display:flex;padding:3rem;margin-bottom:8rem;border:1rem solid #dcd3f4;border-radius:10rem;background:#efe9fb}
.jm-tabs button{flex:1;padding:6rem 4rem;border:0;border-radius:8rem;background:transparent;color:#4b4170;font-size:12rem;font-weight:600;text-align:center;white-space:nowrap}
.jm-tabs button:hover{color:#2e2550;background:rgba(122,95,214,0.10)}
.jm-tabs button[aria-selected="true"]{background:#7a5fd6;color:#ffffff;font-weight:700}

/* Sub-Tool Mode Bar */
.jm-subtools{display:flex;margin:0 -2rem 7rem}
.jm-subtools button{flex:1;display:flex;align-items:center;justify-content:center;margin:0 2rem;padding:5rem 4rem;border:1.5rem solid #d4caf2;border-radius:8rem;background:#f6f2fd;color:#2e2550;font-size:12rem;font-weight:600;text-align:center;white-space:nowrap}
.jm-subtools button svg{margin-right:4rem;flex-shrink:0}
.jm-subtools button:hover{border-color:#7a5fd6;color:#4b33b0}
.jm-subtools button[aria-pressed="true"]{background:#ece5fc;border-color:#7a5fd6;color:#4b33b0;font-weight:700}

/* IMT Top Pinned Element List */
.jm-elist-box{margin-bottom:7rem;padding:7rem 8rem;border:1rem solid #e3dcf5;border-radius:10rem;background:#f6f2fd}
.jm-elist-head{display:flex;align-items:center;justify-content:space-between;margin-bottom:5rem;font-size:11rem;font-weight:600;color:#6c6290}
.jm-elist-scroll{max-height:152rem;overflow-y:auto}
.jm-erow{display:flex;align-items:center;margin-top:3rem;padding:4rem 6rem 4rem 8rem;border:1rem solid #e7dff7;border-radius:8rem;background:#ffffff;cursor:pointer}
.jm-erow:first-child{margin-top:0}
.jm-erow:hover,.jm-erow[data-hov="1"]{background:#f3edfc;border-color:#d9a032}
.jm-erow[data-sel="1"]{border-color:#7a5fd6;background:#ece5fc}
.jm-edot{width:10rem;height:10rem;border-radius:50%;margin-right:7rem;border:1.5rem solid rgba(0,0,0,0.28);flex-shrink:0}
.jm-ename{flex:1;min-width:0;font-size:12rem;font-weight:600;color:#2e2550;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;margin-right:5rem}
.jm-ehint{font-size:10.5rem;color:#7a5fd6;margin-right:8rem;white-space:nowrap;flex-shrink:0}
.jm-emeta{font-size:10.5rem;color:#7a709e;margin-right:4rem;white-space:nowrap}

/* Context Target & In-Place Action Bar */
.jm-targetbar{display:flex;align-items:center;justify-content:space-between;margin:0 0 7rem;padding:5rem 8rem;border:1rem solid #ddd5f3;border-radius:9rem;background:#f6f2fd;font-size:11.5rem;color:#4b4170}
.jm-targetbar[data-live="1"]{border-color:#7a5fd6;background:#ece5fc;color:#4b33b0;font-weight:600}
.jm-targetbar button{padding:2.5rem 7rem;border:1rem solid #c9bdf0;border-radius:999rem;background:#ffffff;color:#4b33b0;font-size:11rem;font-weight:600;white-space:nowrap;margin-left:4rem}
.jm-targetbar button:hover{background:#ece5fc}
.jm-targetbar button[aria-pressed="true"]{background:#7a5fd6;border-color:#7a5fd6;color:#ffffff}
.jm-targetbar button:disabled{opacity:.4;cursor:default}

/* Compact Category Tabs & Style Grid */
.jm-cattabs{display:flex;margin:0 -2rem 6rem}
.jm-cattabs button{flex:1;margin:0 2rem;padding:5rem 4rem;border:1.5rem solid transparent;border-radius:999rem;font-size:11.5rem;font-weight:600;text-align:center;white-space:nowrap}
.jm-cattabs button[data-k="peach"]{background:#fddcc6;color:#7a3c12}
.jm-cattabs button[data-k="peach"][aria-selected="true"]{border-color:#e8925a}
.jm-cattabs button[data-k="lemon"]{background:#fdf0b8;color:#6e520a}
.jm-cattabs button[data-k="lemon"][aria-selected="true"]{border-color:#d9b52e}
.jm-cattabs button[data-k="lime"]{background:#e6f2c6;color:#46600f}
.jm-cattabs button[data-k="lime"][aria-selected="true"]{border-color:#93b83a}
.jm-cattabs button[data-k="mint"]{background:#cdeedb;color:#1d5f3e}
.jm-cattabs button[data-k="mint"][aria-selected="true"]{border-color:#4fae7c}

.jm-cardgrid{display:flex;flex-wrap:wrap;margin:2rem -2.5rem 7rem}
.jm-stylecard{display:flex;flex-direction:column;align-items:center;justify-content:center;width:31.8%;margin:2.5rem;padding:5rem 4rem;border:1.5rem solid #e3dcf5;border-radius:9rem;background:#f6f2fd;color:#2e2550;font-size:11.5rem;font-weight:500}
.jm-stylecard:hover{background:#efe8fb;border-color:#c9bdf0}
.jm-stylecard[aria-pressed="true"]{background:#ece5fc;border-color:#7a5fd6;color:#4b33b0;font-weight:700}
.jm-style-preview{width:100%;height:19rem;margin-bottom:3rem;border-radius:5rem;background:#2b333c;display:flex;align-items:center;justify-content:center;overflow:hidden}

/* Compact Swatch Bar */
.jm-swatchbar{display:flex;flex-direction:column;padding:6rem 9rem;border:1rem solid #e3dcf5;border-radius:10rem;background:#f6f2fd;margin-bottom:7rem}
.jm-swatchrow{display:flex;align-items:center;justify-content:space-between}
.jm-swatchrow + .jm-swatchrow{margin-top:5rem;padding-top:5rem;border-top:1rem solid rgba(122,95,214,0.16)}
.jm-swatchbar-label{font-size:11.5rem;font-weight:600;color:#4b4170;white-space:nowrap}
.jm-swatches{display:flex;align-items:center}
.jm-swatch{width:19rem;height:19rem;margin-left:6rem;padding:0;border-radius:50%;border:2rem solid rgba(46,37,80,0.25)}
.jm-swatch[aria-pressed="true"]{border-color:#7a5fd6;box-shadow:0 0 0 2.5rem rgba(122,95,214,0.34)}

/* Compact Single-Row Stepper Slider (Gameface-safe) */
.jm-slider-rowbox{display:flex;align-items:center;margin:4rem 0;padding:5rem 9rem;border:1rem solid #e3dcf5;border-radius:9rem;background:#f6f2fd}
.jm-srow-lbl{width:104rem;flex-shrink:0;font-size:11.5rem;color:#4b4170;font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;margin-right:6rem}
.jm-step-btn{display:flex;align-items:center;justify-content:center;width:20rem;height:20rem;padding:0;border:1rem solid #c9bdf0;border-radius:50%;background:#ffffff;color:#2e2550;font-size:13rem;font-weight:700;flex-shrink:0}
.jm-step-btn:hover{border-color:#7a5fd6;color:#7a5fd6}
.jm-range-track{position:relative;flex:1;height:20rem;margin:0 7rem;cursor:pointer}
.jm-range-rail{position:absolute;left:0;right:0;top:7rem;height:5rem;border-radius:3rem;background:#e3dcf5}
.jm-range-fill{position:absolute;left:0;top:7rem;height:5rem;border-radius:3rem;background:#6b4fd0}
.jm-range-home{position:absolute;top:3rem;width:2rem;height:13rem;margin-left:-1rem;background:#d9a032}
.jm-range-knob{position:absolute;top:2.5rem;width:15rem;height:15rem;margin-left:-7.5rem;border-radius:50%;background:#7a5fd6;border:2rem solid #fdfcff}
.jm-srow-val{width:64rem;flex-shrink:0;text-align:right;font-size:12rem;font-weight:700;color:#7a5fd6;white-space:nowrap;margin-left:5rem}
.jm-srow-val[data-home="1"]{color:#c98512}

/* Prominent High-Visibility Advanced Fine-Tune Drawer */
.jm-adv-box{margin:7rem 0;border:1.5rem solid #9b82e8;border-left-width:4rem;border-radius:10rem;background:#f2ecfd;overflow:hidden}
.jm-adv-head{display:flex;align-items:center;justify-content:space-between;width:100%;padding:7rem 10rem;border:0;background:transparent;color:#2e2550;text-align:left}
.jm-adv-head:hover{background:rgba(122,95,214,0.10)}
.jm-adv-left{display:flex;align-items:center;min-width:0;flex:1}
.jm-adv-ic{display:flex;align-items:center;justify-content:center;width:22rem;height:22rem;border-radius:6rem;background:#7a5fd6;color:#ffffff;margin-right:7rem;flex-shrink:0}
.jm-adv-txt{display:flex;flex-direction:column;min-width:0}
.jm-adv-txt strong{font-size:12.5rem;color:#2e2550}
.jm-adv-txt small{font-size:10.5rem;color:#6c6290;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.jm-adv-right{display:flex;align-items:center;flex-shrink:0;margin-left:6rem}
.jm-tunebar{margin:0 0 7rem;padding:6rem 8rem;border:1.5rem solid #e0a030;border-radius:9rem;background:#fff3d6;color:#7a5208;font-size:11.5rem;font-weight:700}
.jm-tunebar-row{display:flex;flex-direction:row;align-items:center;justify-content:space-between}
.jm-tunebar-item{display:flex;flex-direction:row;align-items:center;font-weight:600}
.jm-tunebar-val{margin-left:6rem}
.jm-tunebar-txt{flex:1;min-width:0}
.jm-tunebar button{flex-shrink:0;margin-left:8rem;padding:3.5rem 10rem;border:0;border-radius:8rem;background:#b87a12;color:#ffffff;font-size:11rem;font-weight:700;white-space:nowrap}
.jm-tunebar button:hover{background:#9a640a}
.jm-adv-badge{padding:1.5rem 6rem;margin-right:5rem;border-radius:999rem;background:#fff3d6;border:1rem solid #f0c77a;color:#7a5208;font-size:10rem;font-weight:700}
.jm-adv-pill{display:flex;flex-direction:row;align-items:center;padding:2.5rem 8rem;border-radius:999rem;background:#7a5fd6;color:#ffffff;font-size:11rem;font-weight:700}
.jm-adv-pill svg{margin-left:3rem;flex-shrink:0}
.jm-adv-body{padding:6rem 8rem 8rem;border-top:1rem solid #dcd2f5;background:#faf8ff}
.jm-recent-box{margin-bottom:6rem;padding-bottom:6rem;border-bottom:1rem dashed #d4caf2}
.jm-recent-head{display:flex;align-items:center;justify-content:space-between;margin-bottom:5rem;font-size:11rem;font-weight:700;color:#5b4b8a}
.jm-tpl-bar{display:flex;align-items:center;margin-bottom:6rem}
.jm-tpl-input{flex:1;min-width:0;padding:4rem 8rem;border:1rem solid #cfc4f0;border-radius:7rem;background:#ffffff;color:#2e2550;font-family:var(--fontFamily);font-size:11.5rem;outline:none}
.jm-tpl-input:focus{border-color:#7a5fd6}
.jm-tpl-save{margin-left:5rem;padding:4.5rem 10rem;border:0;border-radius:7rem;background:#7a5fd6;color:#ffffff;font-size:11rem;font-weight:700;white-space:nowrap;flex-shrink:0}
.jm-tpl-save:hover{background:#8d73e3}
.jm-recent-chips{display:flex;flex-wrap:wrap;margin:0 -2.5rem}
.jm-tpl-chip{display:flex;flex-direction:row;align-items:center;margin:2.5rem;border:1rem solid #d4caf2;border-radius:8rem;background:#ffffff;overflow:hidden;max-width:100%;flex:0 0 auto}
.jm-tpl-chip:hover{border-color:#7a5fd6}
.jm-tpl-main{display:flex;flex-direction:row;align-items:center;min-height:25rem;padding:4rem 10rem;border:0;background:transparent;color:#2e2550;font-size:11rem;font-weight:600;max-width:260rem;min-width:0}
.jm-tpl-main:hover{background:#ece5fc;color:#4b33b0}
.jm-tpl-chip[data-on="1"]{border-color:#7a5fd6;background:#ece5fc}
.jm-tpl-chip[data-on="1"] .jm-tpl-main{color:#4b33b0;font-weight:700}
.jm-tpl-name{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.jm-rchip-dot{width:8rem;height:8rem;border-radius:50%;border:1rem solid rgba(0,0,0,0.22);margin-right:5rem;flex-shrink:0}
.jm-tpl-act{display:flex;flex-direction:row;align-items:center;justify-content:center;width:22rem;height:25rem;padding:0;border:0;border-left:1rem solid #ece5fa;background:transparent;color:#8a80ad;font-size:11rem;flex-shrink:0}
.jm-tpl-act:hover{background:#ece5fc;color:#4b33b0}
.jm-tpl-act[data-del="1"]:hover{background:#fde4e9;color:#b4373f}
.jm-recent-empty{margin:0;font-size:10.5rem;color:#8a80ad}

/* Compact Capsule Toggles */
.jm-caprow{display:flex;margin:5rem -3rem}
.jm-cap{flex:1;min-width:0;display:flex;align-items:center;margin:0 3rem;padding:5rem 8rem 5rem 6rem;border:1rem solid #ddd5f3;border-radius:10rem;background:#f6f2fd;text-align:left}
.jm-cap:hover{border-color:#c9bdf0}
.jm-cap[data-on="1"]{background:#ece5fc;border-color:#7a5fd6}
.jm-cap-ic{display:flex;align-items:center;justify-content:center;width:26rem;height:26rem;border-radius:50%;background:#fdfcff;color:#7a5fd6;flex-shrink:0}
.jm-cap-tx{flex:1;min-width:0;display:flex;flex-direction:column;margin:0 6rem}
.jm-cap-tx strong{font-size:11.5rem;color:#2e2550;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.jm-cap-tx small{font-size:10rem;color:#6c6290;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.jm-cap[data-on="1"] .jm-cap-tx small{color:#7a5fd6}
.jm-track{display:flex;align-items:center;justify-content:flex-start;width:28rem;height:16rem;padding:2rem;border-radius:9rem;background:#c9bdf0;flex-shrink:0}
.jm-track[data-on="1"]{justify-content:flex-end;background:#7a5fd6}
.jm-track>span{width:12rem;height:12rem;border-radius:6rem;background:#ffffff}

/* Buttons, Pills, List Cards */
.jm-bigaction{display:flex;align-items:center;justify-content:center;width:100%;margin:5rem 0;padding:8rem 10rem;border:0;border-radius:9rem;background:#7a5fd6;color:#ffffff;font-size:12.5rem;font-weight:600}
.jm-bigaction:hover{background:#8d73e3}
.jm-bigaction:disabled{opacity:.42;cursor:default}
.jm-bigaction svg{margin-right:6rem}
.jm-quick{display:flex;flex-wrap:wrap;margin:4rem -2.5rem}
.jm-quick button{margin:2.5rem;padding:4rem 9rem;border:1rem solid #ddd5f3;border-radius:999rem;background:#efe9fb;color:#2e2550;font-size:11.5rem;font-weight:500}
.jm-quick button:hover{background:#e5dbfa;border-color:#c9bdf0}
.jm-quick button[aria-pressed="true"]{background:#7a5fd6;border-color:#7a5fd6;color:#ffffff;font-weight:700}
.jm-quick button:disabled{opacity:.4;cursor:default}
.jm-quick button.jm-danger{background:#fde4e9;border-color:#f0a0a8;color:#b4373f}
.jm-segbar{display:flex;margin:0 -2.5rem 7rem}
.jm-segbar button{flex:1;margin:0 2.5rem;padding:6rem 8rem;border:1.5rem solid #d4caf2;border-radius:9rem;background:#efe9fb;color:#2e2550;font-size:12rem;font-weight:600;text-align:center}
.jm-segbar button:hover{background:#e5dbfa;border-color:#b8a5ea}
.jm-segbar button[aria-pressed="true"]{background:#7a5fd6;border-color:#7a5fd6;color:#ffffff;font-weight:700}

.jm-pill{display:flex;flex-direction:row;align-items:center;margin:0 2rem;padding:1rem 7rem;border:1rem solid #ddd5f3;border-radius:999rem;font-size:10.5rem;color:#2e2550;background:#fdfcff;white-space:nowrap}
.jm-pill[data-tone="mint"]{border-color:#c9bdf0;background:#ece5fc;color:#4b33b0;font-weight:600}
.jm-pill[data-tone="amber"]{border-color:#f0c77a;background:#fff3d6;color:#7a5208;font-weight:600}
.jm-pill[data-tone="rose"]{border-color:#f7a1a6;background:#f7a1a6;color:#6e1a24;font-weight:600}
.jm-pill[data-tone="green"]{border-color:#a8dfc0;background:#a8dfc0;color:#174f33;font-weight:600}
.jm-pill[data-tone="live"]{border-color:#bfe0f7;background:#bfe0f7;color:#174a72;font-weight:600}

.jm-listhead{display:flex;align-items:center;justify-content:space-between;margin:8rem 0 4rem;font-size:11.5rem;font-weight:600;color:#6c6290}
.jm-rulecard{display:flex;align-items:center;margin-top:4rem;padding:5rem 7rem 5rem 9rem;border:1rem solid #e5dcf5;border-radius:9rem;background:#f6f2fd;cursor:pointer}
.jm-rulecard:hover{background:#efe8fb;border-color:#c9bdf0}
.jm-rulecard[data-sel="1"]{border-color:#7a5fd6;background:#ece5fc}
.jm-rulecard-name{flex:1;min-width:0;font-size:12rem;font-weight:600;color:#2e2550;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;margin-right:5rem}
.jm-iconbtn{display:flex;align-items:center;justify-content:center;width:23rem;height:23rem;margin-left:3rem;padding:0;border:0;border-radius:999rem;background:transparent;color:#7a5fd6;flex-shrink:0}
.jm-iconbtn:hover{background:rgba(122,95,214,0.14)}

.jm-foldhead{flex:1;min-width:0;display:flex;align-items:center;padding:5rem 0;border:0;background:transparent;text-align:left;font-size:11.5rem;font-weight:600;color:#6c6290}
.jm-statusline{margin:0 0 7rem;padding:5rem 9rem;border:1rem dashed #c9bdf0;border-radius:8rem;font-size:11.5rem;line-height:1.45;color:#5a5080;background:rgba(236,229,252,0.45)}
.jm-hybrid-banner{display:flex;align-items:center;justify-content:space-between;margin:0 0 7rem;padding:6rem 9rem;border:1.5rem solid #9b59d0;border-radius:9rem;background:#f3e8ff;color:#5b21b6;font-size:11.5rem;font-weight:600}
.jm-toast{margin:0 0 6rem;padding:5rem 9rem;border:1rem solid #f0c77a;border-radius:8rem;background:#fff3d6;color:#7a5208;font-size:11.5rem}
.jm-empty{margin:4rem 0;font-size:11.5rem;color:#6c6290}
.jm-input{width:100%;box-sizing:border-box;padding:6rem 9rem;border:1.5rem solid #c9bdf0;border-radius:8rem;background:#ffffff;color:#2e2550;font-family:var(--fontFamily);font-size:12rem}
.jm-textarea{width:100%;height:76rem;box-sizing:border-box;padding:6rem 8rem;border:1.5rem solid #c9bdf0;border-radius:8rem;background:#ffffff;color:#2e2550;font-family:monospace;font-size:11rem}
.jm-fold{display:flex;align-items:center;justify-content:space-between;width:100%;margin-top:8rem;padding:8rem 2rem 2rem;border:0;border-top:1rem solid #e3dcf5;background:transparent;color:#4b4170;font-size:12rem;font-weight:600;text-align:left}
.jm-reveal{padding:5rem 2rem 2rem;font-size:11.5rem;line-height:1.5;color:#6c6290}
.jm-reveal p{margin:0 0 3rem}

/* Welcome / Changelog Modal (shown once per major version; Cohtml-safe centering & block wrapping) */
.jm-modal-backdrop{position:fixed;left:0;top:0;width:100vw;height:100vh;display:flex;align-items:center;justify-content:center;background:rgba(6,10,18,0.60);pointer-events:auto;z-index:30}
.jm-modal{width:540rem;max-width:90vw;box-sizing:border-box;padding:16rem 18rem;border-radius:16rem;background:#fdfcff;color:#2e2550;border:2rem solid #8a6fd8;box-shadow:0 16rem 42rem rgba(0,0,0,0.55);font-family:var(--fontFamily);overflow:hidden}
.jm-modal-head{display:flex;align-items:center;justify-content:space-between;margin-bottom:10rem}
.jm-modal-title{display:flex;align-items:center}
.jm-modal-title strong{font-size:17rem;font-weight:800;color:#2e2550}
.jm-modal-thanks{display:block;width:100%;box-sizing:border-box;margin:0 0 10rem;padding:9rem 11rem;border-radius:10rem;background:#ece5fc;border:1rem solid #c9bdf0;font-size:12.5rem;line-height:1.55;color:#3c2878;font-weight:600;white-space:normal}
.jm-modal-list{display:block;width:100%;margin:0 0 12rem;padding:0}
.jm-modal-item{display:block;width:100%;box-sizing:border-box;margin-bottom:7rem;padding:8rem 10rem;border-radius:9rem;background:#f6f2fd;border:1rem solid #e3dcf5;overflow:hidden}
.jm-modal-rowhead{display:flex;align-items:center;margin-bottom:4rem}
.jm-modal-rowhead b{font-size:12.5rem;color:#2e2550;font-weight:700}
.jm-modal-desc{display:block;width:100%;font-size:11.5rem;line-height:1.48;color:#4b4170;white-space:normal}
.jm-modal-badge{padding:1.5rem 7rem;margin-right:7rem;border-radius:999rem;background:#7a5fd6;color:#ffffff;font-size:10.5rem;font-weight:700;flex-shrink:0}
.jm-modal-foot{display:flex;align-items:center;justify-content:space-between}
.jm-modal-foot small{font-size:11rem;color:#7a709e}
.jm-modal-ok{padding:8rem 18rem;border:0;border-radius:999rem;background:#7a5fd6;color:#ffffff;font-size:13rem;font-weight:700;cursor:pointer;flex-shrink:0}
.jm-modal-ok:hover{background:#8d73e3}

/* =====================================================================
   Obsidian Telemetry Dark Theme (.jm-theme-vanilla)
   ===================================================================== */
.jm-theme-vanilla .jm-shell{background:#080c12;border-color:#1e2b3c;color:#e6edf5;box-shadow:0 10rem 28rem rgba(0,0,0,0.68)}
.jm-theme-vanilla .jm-brand-icon{background:#131b26;border:1rem solid #2b3d54}
.jm-theme-vanilla .jm-brand-title{color:#e6edf5}
.jm-theme-vanilla .jm-ver{background:#0e2a38;color:#22d3ee;border:1rem solid #1d5d73}
.jm-theme-vanilla .jm-themeswitch{background:#090d14;border:1rem solid #1e2b3c}
.jm-theme-vanilla .jm-themeswitch button{color:#7d91a8!important}
.jm-theme-vanilla .jm-themeswitch button[aria-pressed="true"]{background:#0e2a38;color:#22d3ee!important}
.jm-theme-vanilla .jm-hdr-btn{background:#131b26;color:#b8c7d9;border:1rem solid #1e2b3c}
.jm-theme-vanilla .jm-hdr-btn:hover{background:#192434;color:#22d3ee;border-color:#2b3d54}
.jm-theme-vanilla .jm-hdr-btn[aria-pressed="true"]{background:#0e2a38;color:#22d3ee;border-color:#22d3ee}
.jm-theme-vanilla .jm-main{background:#0d121a}

.jm-theme-vanilla .jm-ctx{background:#131b26;border-color:#1e2b3c}
.jm-theme-vanilla .jm-ctx-pick{color:#e6edf5}
.jm-theme-vanilla .jm-ctx-dot{background:#22d3ee}
.jm-theme-vanilla .jm-ctx-chev{color:#22d3ee}
.jm-theme-vanilla .jm-mini-btn{background:#16202e;border-color:#2b3d54;color:#c9d7e8}
.jm-theme-vanilla .jm-mini-btn:hover{border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-mini-btn[aria-pressed="true"]{background:#0e2a38;border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-ctx-sub,.jm-theme-vanilla .jm-switcher{border-top-color:#1e2b3c;color:#7d91a8}

.jm-theme-vanilla .jm-tabs{background:#090d14;border-color:#1e2b3c}
.jm-theme-vanilla .jm-tabs button{color:#8da2b8}
.jm-theme-vanilla .jm-tabs button:hover{color:#e6edf5;background:rgba(34,211,238,0.08)}
.jm-theme-vanilla .jm-tabs button[aria-selected="true"]{background:#22d3ee;color:#06131c}

.jm-theme-vanilla .jm-subtools button{background:#131b26;border-color:#2b3d54;color:#b8c7d9}
.jm-theme-vanilla .jm-subtools button:hover{border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-subtools button[aria-pressed="true"]{background:#0e2a38;border-color:#22d3ee;color:#22d3ee}

.jm-theme-vanilla .jm-elist-box{background:#090d14;border-color:#1e2b3c}
.jm-theme-vanilla .jm-elist-head{color:#7d91a8}
.jm-theme-vanilla .jm-erow{background:#131b26;border-color:#1e2b3c}
.jm-theme-vanilla .jm-erow:hover,.jm-theme-vanilla .jm-erow[data-hov="1"]{background:#192434;border-color:#fbbf24}
.jm-theme-vanilla .jm-erow[data-sel="1"]{background:#0e2a38;border-color:#22d3ee}
.jm-erow[data-hov="1"],.jm-theme-vanilla .jm-erow[data-hov="1"]{border-color:#fbbf24}
.jm-theme-vanilla .jm-ename{color:#e6edf5}
.jm-theme-vanilla .jm-ehint{color:#22d3ee}
.jm-theme-vanilla .jm-emeta{color:#7d91a8}

.jm-theme-vanilla .jm-targetbar{background:#131b26;border-color:#1e2b3c;color:#8da2b8}
.jm-theme-vanilla .jm-targetbar[data-live="1"]{background:#0e2a38;border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-targetbar button{background:#16202e;border-color:#2b3d54;color:#e6edf5}
.jm-theme-vanilla .jm-targetbar button:hover{border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-targetbar button[aria-pressed="true"]{background:#22d3ee;border-color:#22d3ee;color:#06131c}

.jm-theme-vanilla .jm-cattabs{background:#090d14;padding:2.5rem;border:1rem solid #1e2b3c;border-radius:9rem;margin:0 0 6rem}
.jm-theme-vanilla .jm-cattabs button{border-radius:6rem;margin:0 1.5rem}
.jm-theme-vanilla .jm-cattabs button[data-k="peach"]{background:#2c1b12;color:#fb923c}
.jm-theme-vanilla .jm-cattabs button[data-k="peach"][aria-selected="true"]{border-color:#f97316}
.jm-theme-vanilla .jm-cattabs button[data-k="lemon"]{background:#281f0e;color:#fbbf24}
.jm-theme-vanilla .jm-cattabs button[data-k="lemon"][aria-selected="true"]{border-color:#f59e0b}
.jm-theme-vanilla .jm-cattabs button[data-k="lime"]{background:#1c2914;color:#a3e635}
.jm-theme-vanilla .jm-cattabs button[data-k="lime"][aria-selected="true"]{border-color:#84cc16}
.jm-theme-vanilla .jm-cattabs button[data-k="mint"]{background:#0e2922;color:#34d399}
.jm-theme-vanilla .jm-cattabs button[data-k="mint"][aria-selected="true"]{border-color:#10b981}

.jm-theme-vanilla .jm-stylecard{background:#131b26;border-color:#1e2b3c;color:#b8c7d9}
.jm-theme-vanilla .jm-stylecard:hover{background:#192434;border-color:#2b3d54;color:#e6edf5}
.jm-theme-vanilla .jm-stylecard[aria-pressed="true"]{background:#0e2a38;border-color:#22d3ee;color:#22d3ee}

.jm-theme-vanilla .jm-swatchbar{background:#131b26;border-color:#1e2b3c}
.jm-theme-vanilla .jm-swatchrow + .jm-swatchrow{border-top-color:#1e2b3c}
.jm-theme-vanilla .jm-swatchbar-label{color:#b8c7d9}
.jm-theme-vanilla .jm-swatch[aria-pressed="true"]{border-color:#22d3ee;box-shadow:0 0 0 2.5rem rgba(34,211,238,0.32)}

.jm-theme-vanilla .jm-slider-rowbox{background:#131b26;border-color:#1e2b3c}
.jm-theme-vanilla .jm-srow-lbl{color:#b8c7d9}
.jm-theme-vanilla .jm-step-btn{background:#16202e;border-color:#2b3d54;color:#e6edf5}
.jm-theme-vanilla .jm-step-btn:hover{border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-range-rail{background:#090d14}
.jm-theme-vanilla .jm-range-fill{background:#22d3ee}
.jm-theme-vanilla .jm-range-home{background:#f59e0b}
.jm-theme-vanilla .jm-range-knob{background:#22d3ee;border-color:#06131c}
.jm-theme-vanilla .jm-srow-val{color:#22d3ee}
.jm-theme-vanilla .jm-srow-val[data-home="1"]{color:#fbbf24}

.jm-theme-vanilla .jm-adv-box{background:#101c28;border-color:#1d5d73;border-left-color:#22d3ee}
.jm-theme-vanilla .jm-adv-head{color:#e6edf5}
.jm-theme-vanilla .jm-adv-head:hover{background:rgba(34,211,238,0.08)}
.jm-theme-vanilla .jm-adv-ic{background:#0e2a38;color:#22d3ee;border:1rem solid #1d5d73}
.jm-theme-vanilla .jm-adv-txt strong{color:#e6edf5}
.jm-theme-vanilla .jm-adv-txt small{color:#8da2b8}
.jm-theme-vanilla .jm-tunebar{background:#2b2008;border-color:#fbbf24;color:#fbbf24}
.jm-theme-vanilla .jm-tunebar button{background:#fbbf24;color:#1a1203}
.jm-theme-vanilla .jm-tunebar button:hover{background:#fcd34d}
.jm-theme-vanilla .jm-adv-badge{background:#261d0e;border-color:#785316;color:#fbbf24}
.jm-theme-vanilla .jm-adv-pill{background:#0e2a38;color:#22d3ee;border:1rem solid #22d3ee}
.jm-theme-vanilla .jm-adv-body{background:#0b1119;border-top-color:#1e2b3c}
.jm-theme-vanilla .jm-recent-box{border-bottom-color:#1e2b3c}
.jm-theme-vanilla .jm-recent-head{color:#8da2b8}
.jm-theme-vanilla .jm-tpl-input{background:#131b26;border-color:#2b3d54;color:#e6edf5}
.jm-theme-vanilla .jm-tpl-input:focus{border-color:#22d3ee}
.jm-theme-vanilla .jm-tpl-save{background:#0e2a38;border:1rem solid #22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-tpl-save:hover{background:#13384a}
.jm-theme-vanilla .jm-tpl-chip{background:#131b26;border-color:#2b3d54}
.jm-theme-vanilla .jm-tpl-chip:hover{border-color:#22d3ee}
.jm-theme-vanilla .jm-tpl-main{color:#e6edf5}
.jm-theme-vanilla .jm-tpl-main:hover{background:#0e2a38;color:#22d3ee}
.jm-theme-vanilla .jm-tpl-chip[data-on="1"]{background:#0e2a38;border-color:#22d3ee}
.jm-theme-vanilla .jm-tpl-chip[data-on="1"] .jm-tpl-main{color:#22d3ee}
.jm-theme-vanilla .jm-rchip-dot{border-color:rgba(255,255,255,0.32)}
.jm-theme-vanilla .jm-tpl-act{border-left-color:#1e2b3c;color:#7d91a8}
.jm-theme-vanilla .jm-tpl-act:hover{background:#0e2a38;color:#22d3ee}
.jm-theme-vanilla .jm-tpl-act[data-del="1"]:hover{background:#2d151d;color:#fb7185}
.jm-theme-vanilla .jm-recent-empty{color:#6f8399}

.jm-theme-vanilla .jm-cap{background:#131b26;border-color:#1e2b3c}
.jm-theme-vanilla .jm-cap:hover{border-color:#2b3d54}
.jm-theme-vanilla .jm-cap[data-on="1"]{background:#0e2a38;border-color:#22d3ee}
.jm-theme-vanilla .jm-cap-ic{background:#0d141e;color:#22d3ee}
.jm-theme-vanilla .jm-cap-tx strong{color:#e6edf5}
.jm-theme-vanilla .jm-cap-tx small{color:#7d91a8}
.jm-theme-vanilla .jm-cap[data-on="1"] .jm-cap-tx small{color:#22d3ee}
.jm-theme-vanilla .jm-track{background:#223042}
.jm-theme-vanilla .jm-track[data-on="1"]{background:#22d3ee}
.jm-theme-vanilla .jm-track>span{background:#b8c7d9}
.jm-theme-vanilla .jm-track[data-on="1"]>span{background:#06131c}

.jm-theme-vanilla .jm-bigaction{background:#0e2a38;border:1rem solid #22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-bigaction:hover{background:#13384a}
.jm-theme-vanilla .jm-quick button{background:#131b26;border-color:#2b3d54;color:#b8c7d9}
.jm-theme-vanilla .jm-quick button:hover{background:#192434;color:#22d3ee}
.jm-theme-vanilla .jm-quick button[aria-pressed="true"]{background:#22d3ee;border-color:#22d3ee;color:#06131c}
.jm-theme-vanilla .jm-quick button.jm-danger{background:#2d151d;border-color:#7f2334;color:#fb7185}
.jm-theme-vanilla .jm-segbar button{background:#131b26;border-color:#2b3d54;color:#c9d7e8}
.jm-theme-vanilla .jm-segbar button:hover{background:#192434;color:#22d3ee}
.jm-theme-vanilla .jm-segbar button[aria-pressed="true"]{background:#22d3ee;border-color:#22d3ee;color:#06131c}

.jm-theme-vanilla .jm-pill{background:#16202e;border-color:#2b3d54;color:#b8c7d9}
.jm-theme-vanilla .jm-pill[data-tone="mint"]{background:#0e2a38;border-color:#1d5d73;color:#22d3ee}
.jm-theme-vanilla .jm-pill[data-tone="amber"]{background:#261d0e;border-color:#785316;color:#fbbf24}
.jm-theme-vanilla .jm-pill[data-tone="rose"]{background:#2d151d;border-color:#7f2334;color:#fb7185}
.jm-theme-vanilla .jm-pill[data-tone="green"]{background:#0e2922;border-color:#1f5c4e;color:#34d399}
.jm-theme-vanilla .jm-pill[data-tone="live"]{background:#0e2a38;border-color:#1d5d73;color:#38bdf8}

.jm-theme-vanilla .jm-listhead,.jm-theme-vanilla .jm-foldhead{color:#7d91a8}
.jm-theme-vanilla .jm-rulecard{background:#131b26;border-color:#1e2b3c}
.jm-theme-vanilla .jm-rulecard:hover{background:#192434;border-color:#2b3d54}
.jm-theme-vanilla .jm-rulecard[data-sel="1"]{border-color:#22d3ee;background:#0e2a38}
.jm-theme-vanilla .jm-rulecard-name{color:#e6edf5}
.jm-theme-vanilla .jm-iconbtn{color:#22d3ee}
.jm-theme-vanilla .jm-iconbtn:hover{background:rgba(34,211,238,0.14)}

.jm-theme-vanilla .jm-statusline{border-color:#2b3d54;color:#8da2b8;background:rgba(14,42,56,0.32)}
.jm-theme-vanilla .jm-hybrid-banner{background:#221233;border-color:#a855f7;color:#e9d5ff}
.jm-theme-vanilla .jm-toast{background:#261d0e;border-color:#785316;color:#fbbf24}
.jm-theme-vanilla .jm-empty{color:#7d91a8}
.jm-theme-vanilla .jm-input,.jm-theme-vanilla .jm-textarea{background:#090d14;border-color:#2b3d54;color:#e6edf5}
.jm-theme-vanilla .jm-fold{border-top-color:#1e2b3c;color:#b8c7d9}
.jm-theme-vanilla .jm-reveal{color:#7d91a8}

.jm-theme-vanilla .jm-modal{background:#0d121a;color:#e6edf5;border-color:#22d3ee}
.jm-theme-vanilla .jm-modal-title strong{color:#e6edf5}
.jm-theme-vanilla .jm-modal-thanks{background:#0e2a38;border-color:#1d5d73;color:#bae6fd}
.jm-theme-vanilla .jm-modal-item{background:#131b26;border-color:#1e2b3c}
.jm-theme-vanilla .jm-modal-rowhead b{color:#e6edf5}
.jm-theme-vanilla .jm-modal-desc{color:#b8c7d9}
.jm-theme-vanilla .jm-modal-badge{background:#22d3ee;color:#06131c}
.jm-theme-vanilla .jm-modal-foot small{color:#7d91a8}
.jm-theme-vanilla .jm-modal-ok{background:#22d3ee;color:#06131c}
.jm-theme-vanilla .jm-modal-ok:hover{background:#38e0f5}
`;

const svgIcon = (size, ...children) =>
  h('svg', { 'aria-hidden': true, width: size, height: size, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 1.9, strokeLinecap: 'round', strokeLinejoin: 'round' }, ...children);

const TRASH_ICON = svgIcon(14, h('path', { d: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3' }));
const UNDO_ICON = svgIcon(14, h('path', { d: 'M9 7H4v5' }), h('path', { d: 'M4 12a8 8 0 1 1 2.4 5.7' }));
const REDO_ICON = svgIcon(14, h('path', { d: 'M15 7h5v5' }), h('path', { d: 'M20 12a8 8 0 1 0-2.4 5.7' }));
const EYE_ICON = svgIcon(14, h('path', { d: 'M2 12s3.8-6 10-6 10 6 10 6-3.8 6-10 6-10-6-10-6z' }), h('circle', { cx: 12, cy: 12, r: 2.8 }));
const EYE_OFF_ICON = svgIcon(14, h('path', { d: 'M3 3l18 18M10.6 10.6a2.6 2.6 0 0 0 3.4 3.4M6.5 6.8C4 8.5 2 12 2 12s3.8 6 10 6c1.9 0 3.6-.5 5-1.3M14.2 6.2C18.2 7.1 22 12 22 12s-1 1.6-2.7 3.1' }));
const EDIT_ICON = svgIcon(13, h('path', { d: 'M12 20h9M16.5 3.5a2.1 2.1 0 013 3L7 19l-4 1 1-4 12.5-12.5z' }));
const TUNE_ICON = svgIcon(14, h('path', { d: 'M4 7h16M4 17h16' }), h('circle', { cx: 9, cy: 7, r: 2.4, fill: 'currentColor' }), h('circle', { cx: 15, cy: 17, r: 2.4, fill: 'currentColor' }));
const PEN_ICON = svgIcon(13, h('path', { d: 'M4 20l4.5-1.2L19.2 8.1a1.8 1.8 0 00-2.5-2.5L6 16.3 4 20z' }));
const BEND_ICON = svgIcon(13, h('path', { d: 'M4 18C4 10 10 6 20 6' }), h('circle', { cx: 4, cy: 18, r: 2.2, fill: 'currentColor' }), h('circle', { cx: 20, cy: 6, r: 2.2, fill: 'currentColor' }));
const TRIM_ICON = svgIcon(13, h('circle', { cx: 6.5, cy: 6.5, r: 2.6 }), h('circle', { cx: 6.5, cy: 17.5, r: 2.6 }), h('path', { d: 'M8.7 8.4L19.5 18M8.7 15.6L19.5 6' }));
const PICK_ICON = svgIcon(13, h('path', { d: 'M5 4l6 16 2.3-5.8L19 12 5 4z' }));
const CHEV_DOWN = svgIcon(12, h('path', { d: 'M6 9l6 6 6-6' }));
const CHEV_UP = svgIcon(12, h('path', { d: 'M6 15l6-6 6 6' }));

function linePreviewSvg(kind, hex) {
  const mk = (...ch) => h('svg', { 'aria-hidden': true, width: 60, height: 16, viewBox: '0 0 64 20', fill: 'none' }, ...ch);
  // Gameface ignores stroke-dasharray (dashes came out solid), so dashes are drawn one by one
  const dashes = (y, w, on, off) => {
    let d = '';
    for (let x = 4; x < 60; x += on + off) d += `M${x} ${y}H${Math.min(60, x + on)}`;
    return h('path', { d, stroke: hex, strokeWidth: w });
  };
  if (kind === 1) return mk(h('line', { x1: 4, y1: 10, x2: 60, y2: 10, stroke: hex, strokeWidth: 3.2 }));
  if (kind === 2) return mk(dashes(10, 3, 12, 10));
  if (kind === 3) return mk(h('line', { x1: 4, y1: 7, x2: 60, y2: 7, stroke: hex, strokeWidth: 2.2 }), h('line', { x1: 4, y1: 13, x2: 60, y2: 13, stroke: hex, strokeWidth: 2.2 }));
  if (kind === 4) return mk(dashes(7, 2.2, 12, 10), dashes(13, 2.2, 12, 10));
  if (kind === 5) return mk(h('line', { x1: 4, y1: 7, x2: 60, y2: 7, stroke: hex, strokeWidth: 2.2 }), dashes(13, 2.2, 12, 10));
  if (kind === 20) return mk(h('line', { x1: 4, y1: 5.5, x2: 60, y2: 5.5, stroke: hex, strokeWidth: 4 }), h('line', { x1: 4, y1: 14.5, x2: 60, y2: 14.5, stroke: hex, strokeWidth: 4 }));
  if (kind === 21) return mk(dashes(5.5, 4, 5.6, 2.8), dashes(14.5, 4, 5.6, 2.8));
  if (kind === 7) return mk(dashes(10, 5, 12, 10));
  if (kind === 11) return mk(h('line', { x1: 4, y1: 10, x2: 60, y2: 10, stroke: hex, strokeWidth: 6 }));
  if (kind === 8) return mk(h('path', { d: 'M6 15L12 5L18 15ZM22 15L28 5L34 15ZM38 15L44 5L50 15Z', fill: hex }));
  if (kind === 9) return mk(h('path', { d: 'M8 3v14M18 3v14M28 3v14M38 3v14M48 3v14M58 3v14', stroke: hex, strokeWidth: 4 }));
  if (kind === 10) return mk(
    h('rect', { x: 2, y: 3, width: 60, height: 14, fill: '#B84237' }),
    h('path', { d: 'M7 5h6v3H7zM19 5h6v3h-6zM31 5h6v3h-6zM43 5h6v3h-6zM55 5h5v3h-5zM7 12h6v3H7zM19 12h6v3h-6zM31 12h6v3h-6zM43 12h6v3h-6zM55 12h5v3h-5z', fill: '#E6E6E2' })
  );
  if (kind === 12) return mk(
    h('rect', { x: 4, y: 6, width: 56, height: 8, rx: 3, fill: '#cfd5dc', stroke: '#6c7580', strokeWidth: 1.2 }),
    h('line', { x1: 7, y1: 8, x2: 57, y2: 8, stroke: '#ffffff', strokeWidth: 1.5, opacity: 0.7 })
  );
  if (kind === 13) return mk(
    h('path', { d: 'M5 4h7v3H5zM18 4h7v3h-7zM31 4h7v3h-7zM44 4h7v3h-7zM55 4h5v3h-5z', fill: hex }),
    h('path', { d: 'M5 13h7v3H5zM18 13h7v3h-7zM31 13h7v3h-7zM44 13h7v3h-7zM55 13h5v3h-5z', fill: hex })
  );
  if (kind === 14) return mk(
    h('rect', { x: 2, y: 3, width: 60, height: 14, fill: hex }),
    h('line', { x1: 2, y1: 4, x2: 62, y2: 4, stroke: '#E6E6E2', strokeWidth: 1.6 }),
    h('line', { x1: 2, y1: 16, x2: 62, y2: 16, stroke: '#E6E6E2', strokeWidth: 1.6 }),
    h('path', { d: 'M13 6.5L18 10L13 13.5M29 6.5L34 10L29 13.5M45 6.5L50 10L45 13.5', stroke: '#E6E6E2', strokeWidth: 2, strokeLinecap: 'round', strokeLinejoin: 'round' })
  );
  if (kind === 15) return mk(
    h('rect', { x: 2, y: 3, width: 60, height: 14, fill: hex }),
    h('line', { x1: 2, y1: 4, x2: 62, y2: 4, stroke: '#E6E6E2', strokeWidth: 1.4, opacity: 0.75 }),
    h('line', { x1: 2, y1: 16, x2: 62, y2: 16, stroke: '#E6E6E2', strokeWidth: 1.4, opacity: 0.75 })
  );
  if (kind === 16) return mk(h('path', { d: 'M5 7h8v6H5zM19 7h8v6h-8zM33 7h8v6h-8zM47 7h8v6h-8z', fill: hex }));
  if (kind === 17) return mk(
    h('path', { d: 'M6 4h5l-1 4H7zM18 4h5l-1 4h-3zM30 4h5l-1 4h-3zM42 4h5l-1 4h-3zM54 4h5l-1 4h-3z', fill: hex }),
    h('path', { d: 'M6 16h5l-1-4H7zM18 16h5l-1-4h-3zM30 16h5l-1-4h-3zM42 16h5l-1-4h-3zM54 16h5l-1-4h-3z', fill: hex })
  );
  if (kind === 18) return mk(h('path', { d: 'M8 4v12M18 4v12M28 4v12M38 4v12M48 4v12M58 4v12', stroke: hex, strokeWidth: 2.8 }));
  if (kind === 19) return mk(
    h('line', { x1: 3, y1: 4, x2: 61, y2: 4, stroke: hex, strokeWidth: 1.8 }),
    h('line', { x1: 3, y1: 16, x2: 61, y2: 16, stroke: hex, strokeWidth: 1.8 }),
    h('path', { d: 'M7 16L14 4M17 16L24 4M27 16L34 4M37 16L44 4M47 16L54 4', stroke: hex, strokeWidth: 2.4 })
  );
  return mk(
    h('path', { d: 'M12 10h4M20 10h4M28 10h4M36 10h4M44 10h4', stroke: '#7d91a8', strokeWidth: 2 }),
    h('path', { d: 'M26 5l12 10M38 5L26 15', stroke: '#fb7185', strokeWidth: 2.4, strokeLinecap: 'round' })
  );
}

function symPaths(kind, hex) {
  const p = { fill: 'none', stroke: hex, strokeWidth: 2.4, strokeLinecap: 'round', strokeLinejoin: 'round' };
  if (kind === 0) return [h('path', { key: 'a', ...p, d: 'M14 21V5M9 10l5-6 5 6' })];
  if (kind === 1) return [h('path', { key: 'a', ...p, d: 'M18 21V11Q18 8 14 8H7M11 4.5L7 8l4 3.5' })];
  if (kind === 2) return [h('path', { key: 'a', ...p, d: 'M10 21V11Q10 8 14 8H21M17 4.5L21 8l-4 3.5' })];
  if (kind === 3) return [h('path', { key: 'a', ...p, d: 'M16 21V5M12.5 8.5L16 5l3.5 3.5M16 14Q16 11 11 11H7M10 8L7 11l3 3' })];
  if (kind === 4) return [h('path', { key: 'a', ...p, d: 'M12 21V5M8.5 8.5L12 5l3.5 3.5M12 14Q12 11 17 11H21M18 8L21 11l-3 3' })];
  if (kind === 6) return [h('path', { key: 'a', ...p, d: 'M18 21V10a4.5 4.5 0 0 0-9 0v7M5.5 14L9 17.5L12.5 14' })];
  if (kind === 7) return [h('path', { key: 'a', ...p, d: 'M20 20C20 12 14 10 9 7M13 5L8 7l2 5' })];
  if (kind === 8) return [h('path', { key: 'a', ...p, d: 'M8 20C8 12 14 10 19 7M15 5l5 2-2 5' })];
  if (kind === 9) return [h('path', { key: 'a', ...p, d: 'M8 20C10 13 13 8 20 5M15 4l5.5 1-2.5 5' })];
  if (kind === 10) return [h('path', { key: 'a', ...p, d: 'M17 20C15 13 13 9 7 7M12 5L6.5 7l2.5 5' })];
  if (kind === 11) return [h('polygon', { key: 'a', ...p, points: '6,5 22,5 14,20' })];
  if (kind === 13) return [h('polygon', { key: 'a', ...p, points: '14,3 21,12 14,21 7,12' })];
  if (kind === 14) return [h('path', { key: 'a', ...p, strokeWidth: 3.0, d: 'M6 16L14 7L22 16' })];
  if (kind === 15) return [
    h('polygon', { key: 'a', ...p, strokeWidth: 2.0, points: '5,4 23,4 14,21' }),
    h('polygon', { key: 'b', ...p, strokeWidth: 1.5, points: '9.5,7.2 18.5,7.2 14,15.5' })
  ];
  if (kind === 16) return [h('path', { key: 'a', ...p, d: 'M10 21V14.5Q10 12.5 12 10.5L18.5 4M13.5 4H18.5V9' })];
  if (kind === 17) return [h('path', { key: 'a', ...p, d: 'M18 21V14.5Q18 12.5 16 10.5L9.5 4M14.5 4H9.5V9' })];
  if (kind === 18) return [h('path', { key: 'a', ...p, d: 'M10 21V4.5M6.8 7.7L10 4.5l3.2 3.2M10 17.5Q10 15.5 12 13.5L17.5 8M13.2 8H17.5V12.3' })];
  if (kind === 19) return [h('path', { key: 'a', ...p, d: 'M18 21V4.5M14.8 7.7L18 4.5l3.2 3.2M18 17.5Q18 15.5 16 13.5L10.5 8M14.8 8H10.5V12.3' })];
  return [];
}

function symPreviewSvg(kind, hex) {
  if (kind === 12) return h('span', { style: { color: hex, fontSize: '11.5rem', fontWeight: 800, letterSpacing: '1rem' } }, 'Tt');
  return h('svg', { 'aria-hidden': true, width: 24, height: 18, viewBox: '0 0 28 24', fill: 'none' }, ...symPaths(kind, hex));
}

// Compact Single-Row Mouse-Draggable Stepper Slider (Gameface-safe, ~32rem tall!)
function CompactSlider({ label, value, min, max, step, homeValue, format, onChange }) {
  const trackRef = useRef(null);
  const cleanupRef = useRef(null);
  const [dragVal, setDragVal] = useState(null);
  useEffect(() => () => { cleanupRef.current?.(); }, []);

  const cur = dragVal == null ? value : dragVal;
  const clamp = v => Math.max(min, Math.min(max, Math.round(v / step) * step));
  const pos = v => Math.max(0, Math.min(100, ((v - min) / (max - min)) * 100));
  const atX = clientX => {
    const r = trackRef.current?.getBoundingClientRect();
    if (!r || !r.width) return value;
    const f = Math.max(0, Math.min(1, (clientX - r.left) / r.width));
    return clamp(min + f * (max - min));
  };
  const onDown = e => {
    if (e.button !== 0) return;
    e.stopPropagation();
    e.preventDefault();
    cleanupRef.current?.();
    let v = atX(e.clientX);
    let lastSent = value;
    setDragVal(v);
    if (Math.abs(v - lastSent) >= step * 0.5) {
      lastSent = v;
      onChange(+v.toFixed(3));
    }
    const finish = () => {
      cleanupRef.current = null;
      window.removeEventListener('mousemove', move, true);
      window.removeEventListener('mouseup', finish, true);
      window.removeEventListener('blur', finish);
      setDragVal(null);
      if (Math.abs(v - lastSent) > 1e-4) {
        lastSent = v;
        onChange(+v.toFixed(3));
      }
    };
    const move = m => {
      if (typeof m.buttons === 'number' && (m.buttons & 1) === 0) { finish(); return; }
      v = atX(m.clientX);
      setDragVal(v);
      if (Math.abs(v - lastSent) >= step * 0.5) {
        lastSent = v;
        onChange(+v.toFixed(3));
      }
    };
    cleanupRef.current = finish;
    window.addEventListener('mousemove', move, true);
    window.addEventListener('mouseup', finish, true);
    window.addEventListener('blur', finish);
  };
  const isHome = homeValue != null && Math.abs(cur - homeValue) < step * 0.6;
  return h('div', { className: 'jm-slider-rowbox' },
    h('span', { className: 'jm-srow-lbl', title: label }, label),
    h('button', { type: 'button', className: 'jm-step-btn', onClick: () => onChange(+clamp(value - step).toFixed(3)) }, '−'),
    h('div', { ref: trackRef, className: 'jm-range-track', onMouseDown: onDown },
      h('span', { className: 'jm-range-rail' }),
      h('span', { className: 'jm-range-fill', style: { width: pos(cur) + '%' } }),
      homeValue != null && h('span', { className: 'jm-range-home', style: { left: pos(homeValue) + '%' } }),
      h('span', { className: 'jm-range-knob', style: { left: pos(cur) + '%' } })
    ),
    h('button', { type: 'button', className: 'jm-step-btn', onClick: () => onChange(+clamp(value + step).toFixed(3)) }, '+'),
    h('span', { className: 'jm-srow-val', 'data-home': isHome ? '1' : '0' }, format(cur))
  );
}

function CapsuleToggle({ on, title, sub, icon, onToggle }) {
  return h('button', { type: 'button', className: 'jm-cap', 'data-on': on ? '1' : '0', role: 'switch', 'aria-checked': on, onClick: onToggle },
    h('span', { className: 'jm-cap-ic' }, icon),
    h('span', { className: 'jm-cap-tx' }, h('strong', null, title), h('small', null, sub)),
    h('span', { className: 'jm-track', 'data-on': on ? '1' : '0', 'aria-hidden': true }, h('span', null))
  );
}

function SwatchBar({ label, activeId, showShuto = true, onPick }) {
  const stdColors = COLORS.filter(c => !c.shuto);
  const shutoColors = COLORS.filter(c => c.shuto);
  const renderDots = list => h('div', { className: 'jm-swatches' },
    list.map(c => h('button', {
      key: c.id, type: 'button', title: c.label,
      className: 'jm-swatch', 'aria-pressed': activeId === c.id,
      style: { background: c.hex },
      onClick: () => onPick(c.id)
    }))
  );
  return h('div', { className: 'jm-swatchbar' },
    h('div', { className: 'jm-swatchrow' },
      h('span', { className: 'jm-swatchbar-label' }, label),
      renderDots(stdColors)
    ),
    showShuto && h('div', { className: 'jm-swatchrow' },
      h('span', { className: 'jm-swatchbar-label' }, '首都高色板'),
      renderDots(shutoColors)
    )
  );
}

function ToolbarButton() {
  readStrings();
  const raw = useValue(state$) || '{}';
  let st = {};
  try { st = JSON.parse(raw); } catch {}
  return h(Tooltip, { tooltip: '交通标线画家' },
    h(FloatingButton, {
      src: ICON_SRC,
      selected: !!st.Active,
      onSelect: () => trigger('JunctionMarkings', 'toggleTool')
    })
  );
}

function WelcomeModal({ onDismiss }) {
  const stop = e => e.stopPropagation();
  return h('div', { className: 'jm-modal-backdrop', onMouseDown: stop, onMouseUp: stop, onClick: stop },
    h('div', { className: 'jm-modal', role: 'dialog', 'aria-label': '交通标线画家 v0.3.0 更新公告' },
      h('div', { className: 'jm-modal-head' },
        h('div', { className: 'jm-modal-title' },
          h('div', { className: 'jm-brand-icon' }, h('img', { src: ICON_SRC, alt: '' })),
          h('strong', null, '交通标线画家 · v0.3.0')
        ),
        h('button', { type: 'button', className: 'jm-hdr-btn', title: '关闭', onClick: onDismiss }, '×')
      ),
      h('div', { className: 'jm-modal-thanks' },
        '感谢订阅「交通标线画家」！零 Harmony、零外部资产依赖、零原版存档污染。本次 v0.3.0 带来了全新简约风格紧凑界面与跨区联合画线：'
      ),
      h('div', { className: 'jm-modal-list' },
        h('div', { className: 'jm-modal-item' },
          h('div', { className: 'jm-modal-rowhead' },
            h('span', { className: 'jm-modal-badge' }, '界面重构'),
            h('b', null, '简约风格 4 工作台 + 列表悬停高亮：')
          ),
          h('div', { className: 'jm-modal-desc' }, '面板大幅瘦身，本路口标线/填充/字标置顶带色点显示，鼠标移到哪行地图上就实时金光高亮哪条，画线、手动调整与剪切原地一键切换。')
        ),
        h('div', { className: 'jm-modal-item' },
          h('div', { className: 'jm-modal-rowhead' },
            h('span', { className: 'jm-modal-badge' }, '跨区联合'),
            h('b', null, '路口 + 相邻路段 Shift 联合选区：')
          ),
          h('div', { className: 'jm-modal-desc' }, '点顶部「+ 扩选」后按住 Shift+左键可把路口与相邻匝道/路段合成同一工作区，跨接缝一笔连续画线与导流岛整体闭合填充。')
        ),
        h('div', { className: 'jm-modal-item' },
          h('div', { className: 'jm-modal-rowhead' },
            h('span', { className: 'jm-modal-badge' }, '双线对齐'),
            h('b', null, '双黄线左右子锚点 + 实时预览：')
          ),
          h('div', { className: 'jm-modal-desc' }, '拉近镜头或鼠标靠近对向双黄线自动弹出金色左右子锚点，已画线支持一键屏幕左/中/右贴线，画笔宽度与渐变实时预览。')
        ),
        h('div', { className: 'jm-modal-item' },
          h('div', { className: 'jm-modal-rowhead' },
            h('span', { className: 'jm-modal-badge' }, '存档安全'),
            h('b', null, '防丢线写保护 + .bak 自动备份：')
          ),
          h('div', { className: 'jm-modal-desc' }, '改路暂未匹配的路口会原样保留不丢失，读档异常锁定写保护，大城 6ms 分帧建网流畅不卡顿。')
        )
      ),
      h('div', { className: 'jm-modal-foot' },
        h('small', null, '此公告每个大版本仅展示一次，可在「预设/存档」中随时回看'),
        h('button', { type: 'button', className: 'jm-modal-ok', onClick: onDismiss }, '知道了，开始画线')
      )
    )
  );
}

function StudioPanel() {
  readStrings();
  const raw = useValue(state$) || '{}';
  const areasRaw = useValue(areas$) || '[]';
  const exportedJson = useValue(exported$) || '';
  const st = useMemo(() => parseJson(raw, {}), [raw]);
  const junctions = useMemo(() => parseJson(areasRaw, []), [areasRaw]);
  const [theme, setTheme] = useState(readTheme);
  const [manageOpen, setManageOpen] = useState(false);
  const [switcherOpen, setSwitcherOpen] = useState(false);
  const [searchQuery, setSearchQuery] = useState('');
  const [regionsOpen, setRegionsOpen] = useState(false);
  const [lineCat, setLineCat] = useState('along');
  const [symCat, setSymCat] = useState('std');
  const [advOpen, setAdvOpen] = useState(() => readStorage('jm.advOpen', '0') === '1');
  const [foldOpen, setFoldOpen] = useState(false);
  const [renameKey, setRenameKey] = useState('');
  const [renameDraft, setRenameDraft] = useState('');
  const [tplName, setTplName] = useState('');
  const [tplRenameId, setTplRenameId] = useState('');
  const [tplRenameDraft, setTplRenameDraft] = useState('');
  const [importText, setImportText] = useState('');
  const [position, setPosition] = useState(null);
  const [dock, setDock] = useState(() => ({ top: 68, bottom: (window.innerHeight || 1080) - 118 }));
  const [manualWelcome, setManualWelcome] = useState(false);
  const [dismissedLocal, setDismissedLocal] = useState(false);
  const panelRef = useRef(null);
  const dragRef = useRef(null);
  const elistRef = useRef(null);
  const pickHoverId = useValue(pickHover$) || '';
  const mainScrollRef = useRef(null);
  const advBoxRef = useRef(null);

  const active = !!st.Active;
  const activeKey = st.JunctionKey || '';
  const selCurveId = st.SelectedCurveId || '';
  const selFillerId = st.SelectedFillerId || '';

  const setHover = (kind, id) => trigger('JunctionMarkings', 'setHoverItem', JSON.stringify({ Kind: kind || '', Id: id || '' }));
  const clearHover = () => setHover('', '');

  useEffect(() => {
    if (!active) {
      setPosition(null);
      setManageOpen(false);
      setSwitcherOpen(false);
      setRegionsOpen(false);
      setSearchQuery('');
      setRenameKey('');
      setRenameDraft('');
      clearHover();
      return;
    }
    const measure = () => setDock(prev => {
      const next = measureDock();
      return next.top === prev.top && next.bottom === prev.bottom ? prev : next;
    });
    measure();
    const timer = setInterval(measure, 1200);
    return () => clearInterval(timer);
  }, [active]);

  useEffect(() => {
    setSwitcherOpen(false);
    clearHover();
  }, [activeKey]);

  // Rows keep their order; the list scrolls to the row that is selected, or under the mouse on the road, when it is out of view
  const showRow = attr => {
    const box = elistRef.current;
    const row = box && Array.from(box.children).find(r => r.getAttribute(attr) === '1');
    if (!row) return;
    const b = box.getBoundingClientRect(), r = row.getBoundingClientRect();
    if (r.top < b.top) box.scrollTop -= b.top - r.top;
    else if (r.bottom > b.bottom) box.scrollTop += r.bottom - b.bottom;
  };
  useEffect(() => { if (elistRef.current) elistRef.current.scrollTop = 0; }, [activeKey]);
  useEffect(() => showRow('data-sel'), [selCurveId, selFillerId, activeKey]);
  useEffect(() => showRow('data-hov'), [pickHoverId]);

  useEffect(() => {
    const endDrag = () => { dragRef.current = null; };
    const move = e => {
      if (!dragRef.current) return;
      const r = panelRef.current?.getBoundingClientRect();
      setPosition(clampPosition(e.clientX - dragRef.current.x, e.clientY - dragRef.current.y, r?.width || 468, Math.max(r?.height || 400, 220), window.innerWidth, window.innerHeight));
    };
    const key = e => { if (e.key === 'Escape' && active) trigger('JunctionMarkings', 'toggleTool'); };
    window.addEventListener('mousemove', move);
    window.addEventListener('mouseup', endDrag, true);
    window.addEventListener('blur', endDrag);
    window.addEventListener('keydown', key);
    return () => {
      window.removeEventListener('mousemove', move);
      window.removeEventListener('mouseup', endDrag, true);
      window.removeEventListener('blur', endDrag);
      window.removeEventListener('keydown', key);
      dragRef.current = null;
    };
  }, [active]);

  const showWelcome = manualWelcome || (!!st.ShowWelcome && !dismissedLocal);
  const dismissWelcome = () => {
    setManualWelcome(false);
    setDismissedLocal(true);
    trigger('JunctionMarkings', 'dismissWelcome');
  };

  if (!active) {
    if (!showWelcome) return null;
    return h('div', { className: 'jm-root' + (theme === 'vanilla' ? ' jm-theme-vanilla' : '') },
      h('style', null, STYLES),
      h(WelcomeModal, { onDismiss: dismissWelcome })
    );
  }

  const ls = st.LineStyle || { Kind: 1, Color: 0, Width: 0.16, DashLength: 2, GapLength: 2, DoubleGap: 0.20, CrosswalkLength: 3, EndLaneWidth: 0, LateralOffset: 0, SharkBase: 0.5, SharkHeight: 0.65, SharkGap: 0.25, FlipSide: false, Layer: 1 };
  const fb = st.FillerBrush || { Kind: 1, Color: 0, BorderColor: 0, DrawBorder: true, BorderWidth: 0.18, StripeWidth: 0.4, StripeSpacing: 0.95, AngleDeg: 45, HeightOffset: 0 };
  const sb = st.SymbolBrush || { Kind: 0, Color: 0, Text: 'BUS', Width: 1.6, Length: 3.5, YawOffsetDeg: 0, RepeatCount: 1 };

  const patchLine = patch => trigger('JunctionMarkings', 'setLineStyle', JSON.stringify({ ...ls, ...patch }));
  const patchFill = patch => trigger('JunctionMarkings', 'setFillerBrush', JSON.stringify({ ...fb, ...patch }));
  const patchSym = patch => trigger('JunctionMarkings', 'setSymbolBrush', JSON.stringify({ ...sb, ...patch }));
  // Arrow width is a ratio of the length; 0.46 is the stock proportion. Triangles, diamond and text always use it.
  const isArrowSym = k => k !== 11 && k !== 12 && k !== 13 && k !== 15;
  const symRatio = (sb.Width || 1.6) / ((sb.Length || 3.5) * 0.46);
  const symWidth = (len, ratio) => +(len * 0.46 * ratio).toFixed(3);
  const pickSym = (kind, extra) => patchSym({ Kind: kind, ...extra, ...(isArrowSym(kind) ? null : { Width: symWidth(sb.Length || 3.5, 1) }) });

  const stop = e => e.stopPropagation();
  const pickTheme = k => e => { stop(e); setTheme(k); writeStorage('jm.theme', k); };
  const toggleAdv = () => {
    setAdvOpen(prev => {
      const next = !prev;
      writeStorage('jm.advOpen', next ? '1' : '0');
      if (next) {
        setTimeout(() => {
          const main = mainScrollRef.current;
          const box = advBoxRef.current;
          if (!main || !box) return;
          try {
            const mr = main.getBoundingClientRect();
            const br = box.getBoundingClientRect();
            const target = main.scrollTop + (br.top - mr.top) - 6;
            const maxTop = Math.max(0, main.scrollHeight - main.clientHeight);
            main.scrollTop = Math.max(0, Math.min(maxTop, target));
          } catch {}
        }, 30);
      }
      return next;
    });
  };
  const startDrag = e => {
    if (e.button !== 0) return;
    const rect = panelRef.current?.getBoundingClientRect() || { left: position?.x || 12, top: position?.y || dock.top };
    dragRef.current = { x: e.clientX - rect.left, y: e.clientY - rect.top };
    e.preventDefault();
    stop(e);
  };

  const curves = st.Curves || [];
  const fillers = st.Fillers || [];
  const symbols = st.Symbols || [];

  const mode = st.Mode || 0;
  const activeTab = manageOpen
    ? 'manage'
    : (mode === 4 ? 'fills' : mode === 5 ? 'symbols' : 'lines');

  const selectMainTab = t => {
    clearHover();
    if (t === 'manage') {
      setManageOpen(true);
      if (st.HasJunction) trigger('JunctionMarkings', 'exportJson');
      return;
    }
    setManageOpen(false);
    if (t === 'lines') {
      if (mode !== 1 && mode !== 2 && mode !== 3) trigger('JunctionMarkings', 'setMode', 1);
    } else if (t === 'fills') {
      trigger('JunctionMarkings', 'setMode', 4);
    } else if (t === 'symbols') {
      trigger('JunctionMarkings', 'setMode', 5);
    }
  };

  const junctionLabel = !st.HasJunction
    ? '选择路口、环岛或路段'
    : (st.DisplayName && st.DisplayName.length > 0)
      ? st.DisplayName
      : st.IsHybridCluster
        ? `联合区域 (${st.NodeCount || 1}路口+${st.EdgeCount || 1}段)`
        : st.IsRoadSegment
          ? `路段 / 高架桥 (${st.EdgeCount || 1} 段)`
          : st.IsVanillaRoundabout
            ? '原版环岛'
            : st.IsMultiNodeCluster
              ? `多节点环岛 (${st.NodeCount} 节点)`
              : '标准路口';

  const startRename = (key, curName) => { setRenameKey(key); setRenameDraft(curName || ''); };
  const commitRename = (key, name) => {
    trigger('JunctionMarkings', 'renameJunction', JSON.stringify({ Key: key, Name: (name || '').trim() }));
    setRenameKey('');
    setRenameDraft('');
  };
  const renderRenameBox = (key, autoName) => h('div', {
    key: 'rbox-' + key,
    style: { display: 'flex', alignItems: 'center', margin: '4rem 0 6rem', padding: '5rem 7rem', borderRadius: '8rem', background: 'rgba(56,189,248,0.08)', border: '1rem solid rgba(56,189,248,0.28)' },
    onClick: stop
  },
    h('input', {
      className: 'jm-input',
      style: { flex: 1, padding: '4rem 7rem', fontSize: '11.5rem', marginRight: '4rem' },
      value: renameDraft,
      placeholder: autoName ? `留空恢复路名：${autoName}` : '输入自定义名称（如：沙江大道×通学路）',
      onKeyDown: e => {
        stop(e);
        if (e.key === 'Enter') commitRename(key, renameDraft);
        else if (e.key === 'Escape') { setRenameKey(''); setRenameDraft(''); }
      },
      onChange: e => setRenameDraft(e.target.value)
    }),
    h('button', { type: 'button', className: 'jm-mini-btn', onClick: () => commitRename(key, renameDraft) }, '保存'),
    h('button', { type: 'button', className: 'jm-mini-btn', onClick: () => commitRename(key, '') }, '还原'),
    h('button', { type: 'button', className: 'jm-mini-btn', onClick: () => { setRenameKey(''); setRenameDraft(''); } }, '×')
  );

  const alignEndpoint = (isStart, side) => trigger('JunctionMarkings', 'alignCurveEndpoint', JSON.stringify({ IsStart: !!isStart, Side: side }));
  const renderDoubleLineAlignBar = () => {
    const hasSel = !!(st.SelectedCurveId && curves.some(c => c.Id === st.SelectedCurveId && !c.IsBoundary));
    if (!hasSel) return null;
    const sDL = !!st.SelCurveStartHasDL;
    const eDL = !!st.SelCurveEndHasDL;
    const sOff = !!st.SelCurveStartOff;
    const eOff = !!st.SelCurveEndOff;
    if (sDL !== eDL) {
      const isStart = sDL;
      const isOff = isStart ? sOff : eOff;
      return h('div', { key: 'dlalign', className: 'jm-targetbar', 'data-live': isOff ? '1' : '0' },
        h('span', null, '双黄线端对齐'),
        h('div', { style: { display: 'flex', alignItems: 'center', flexShrink: 0 } },
          h('button', { type: 'button', onClick: () => alignEndpoint(isStart, -1) }, '← 贴左线'),
          h('button', { type: 'button', 'aria-pressed': !isOff, onClick: () => alignEndpoint(isStart, 0) }, '居中'),
          h('button', { type: 'button', onClick: () => alignEndpoint(isStart, 1) }, '贴右线 →')
        )
      );
    }
    return h('div', { key: 'dlalign' },
      h('div', { className: 'jm-targetbar', 'data-live': sOff ? '1' : '0' },
        h('span', null, '起点双线对齐'),
        h('div', { style: { display: 'flex', alignItems: 'center', flexShrink: 0 } },
          h('button', { type: 'button', onClick: () => alignEndpoint(true, -1) }, '← 贴左'),
          h('button', { type: 'button', 'aria-pressed': !sOff, onClick: () => alignEndpoint(true, 0) }, '居中'),
          h('button', { type: 'button', onClick: () => alignEndpoint(true, 1) }, '贴右 →')
        )
      ),
      h('div', { className: 'jm-targetbar', 'data-live': eOff ? '1' : '0' },
        h('span', null, '终点双线对齐'),
        h('div', { style: { display: 'flex', alignItems: 'center', flexShrink: 0 } },
          h('button', { type: 'button', onClick: () => alignEndpoint(false, -1) }, '← 贴左'),
          h('button', { type: 'button', 'aria-pressed': !eOff, onClick: () => alignEndpoint(false, 0) }, '居中'),
          h('button', { type: 'button', onClick: () => alignEndpoint(false, 1) }, '贴右 →')
        )
      )
    );
  };

  const renderSavedRegionsList = () => {
    const q = (searchQuery || '').trim().toLowerCase();
    const visible = junctions.filter(j => {
      const nonEmpty = j.Key === st.JunctionKey || (j.CurveCount || 0) > 0 || (j.FillerCount || 0) > 0 || (j.SymbolCount || 0) > 0;
      if (!nonEmpty) return false;
      if (!q) return true;
      return String(j.DisplayName || '').toLowerCase().includes(q) || String(j.AutoName || '').toLowerCase().includes(q);
    });
    if (visible.length === 0)
      return h('p', { key: 'emp', className: 'jm-empty' }, q ? '未找到匹配的路口或路段' : '还没有配置标线的区域。直接在地图上单击任意路口、环岛或路段即可开始。');
    return h('div', { key: 'jlist' },
      visible.map((j, idx) => {
        const isCurrent = j.Key === st.JunctionKey;
        const tag = j.IsHybridCluster
          ? `${j.NodeCount || 1}口+${j.EdgeCount || 1}段`
          : j.IsRoadSegment ? `${j.EdgeCount || 1}段` : `${j.ArmCount}口`;
        const title = (j.DisplayName && j.DisplayName.length > 0)
          ? `${j.DisplayName} · ${tag}`
          : j.IsRoadSegment ? `路段/高架 #${idx + 1} · ${tag}` : `路口 #${idx + 1} · ${tag}`;
        const isEditingThis = renameKey === j.Key;
        return h('div', { key: j.Key },
          h('div', {
            className: 'jm-rulecard',
            'data-sel': isCurrent ? '1' : '0',
            onClick: () => {
              setSwitcherOpen(false);
              setManageOpen(false);
              trigger('JunctionMarkings', 'selectJunction', j.Key);
            }
          },
            h('span', { className: 'jm-rulecard-name' }, title),
            h('span', { className: 'jm-pill', 'data-tone': j.IsHybridCluster ? 'amber' : (j.IsRoadSegment ? 'live' : 'mint') }, `${j.CurveCount || 0} 项`),
            j.FillerCount > 0 && h('span', { className: 'jm-pill', 'data-tone': 'green' }, `${j.FillerCount} 填充`),
            h('button', {
              type: 'button', className: 'jm-iconbtn', title: '重命名该路口/路段',
              onClick: e => { stop(e); startRename(j.Key, j.CustomName || j.DisplayName || ''); }
            }, EDIT_ICON),
            h('button', {
              type: 'button', className: 'jm-iconbtn', title: '清空该区域全部标线',
              onClick: e => { stop(e); trigger('JunctionMarkings', 'clearJunctionByKey', j.Key); }
            }, TRASH_ICON)
          ),
          isEditingThis && renderRenameBox(j.Key, j.AutoName)
        );
      })
    );
  };

  let bodyNodes = [];

  if (!st.HasJunction && !manageOpen) {
    // Clean Unselected Entry Screen (no empty disabled tabs!)
    const pickFilter = st.PickTargetFilter || 0;
    const hasRegions = (st.TotalJunctions || 0) > 0;
    bodyNodes = [
      h('div', { key: 'pf', className: 'jm-segbar' },
        [
          { id: 0, label: '智能选区' },
          { id: 1, label: '仅选路口' },
          { id: 2, label: '仅选路段' }
        ].map(opt => h('button', {
          key: opt.id, type: 'button', 'aria-pressed': pickFilter === opt.id,
          onClick: () => trigger('JunctionMarkings', 'setPickTargetFilter', opt.id)
        }, opt.label))
      ),
      h('div', { key: 'lh', className: 'jm-listhead' },
        h('button', { type: 'button', className: 'jm-foldhead', 'aria-expanded': regionsOpen, onClick: () => setRegionsOpen(v => !v) },
          h('span', null, `最近编辑的路口 / 路段 (${st.TotalJunctions || 0})`),
          hasRegions && h('span', { className: 'jm-ctx-chev' }, regionsOpen ? CHEV_UP : CHEV_DOWN)
        ),
        h('button', { type: 'button', className: 'jm-mini-btn', onClick: () => selectMainTab('manage') }, '存档与设置 ›')
      ),
      hasRegions && regionsOpen && h('input', {
        key: 'sq', className: 'jm-input', style: { marginBottom: '5rem' },
        value: searchQuery,
        placeholder: '搜索路口 / 路段名称...',
        onKeyDown: stop,
        onChange: e => setSearchQuery(e.target.value)
      }),
      // With nothing saved yet the list holds the "click a junction to start" note, so it is never folded then
      (!hasRegions || regionsOpen) && renderSavedRegionsList()
    ];
  } else {
    // Pinned Compact Top Junction Context Strip
    if (st.HasJunction) {
      const expanding = mode === 0;
      bodyNodes.push(
        h('div', { key: 'ctx', className: 'jm-ctx' },
          h('div', { className: 'jm-ctx-top' },
            h('button', { type: 'button', className: 'jm-ctx-pick', onClick: () => setSwitcherOpen(v => !v) },
              h('span', { className: 'jm-ctx-dot' }),
              h('span', { className: 'jm-ctx-name' }, junctionLabel),
              h('span', { className: 'jm-ctx-chev' }, switcherOpen ? CHEV_UP : CHEV_DOWN)
            ),
            h('div', { className: 'jm-ctx-actions' },
              h('button', {
                type: 'button', className: 'jm-mini-btn', 'aria-pressed': expanding,
                title: '进入扩选模式：按住 Shift+左键将相邻路段或路口合并进当前联合区域',
                onClick: () => {
                  setManageOpen(false);
                  trigger('JunctionMarkings', 'setMode', expanding ? 1 : 0);
                }
              }, expanding ? '完成扩选' : '+ 扩选'),
              h('button', {
                type: 'button', className: 'jm-mini-btn', 'aria-pressed': !!st.HideVanillaLines,
                title: '隐藏/显示原版标线',
                onClick: () => trigger('JunctionMarkings', 'setHideVanillaLines', !st.HideVanillaLines)
              }, st.HideVanillaLines ? '原版线:隐' : '原版线'),
              h('button', {
                type: 'button', className: 'jm-mini-btn', 'aria-pressed': !!st.HideVanillaArrows,
                title: '隐藏/显示原版箭头',
                onClick: () => trigger('JunctionMarkings', 'setHideVanillaArrows', !st.HideVanillaArrows)
              }, st.HideVanillaArrows ? '箭头:隐' : '箭头'),
              h('button', {
                type: 'button', className: 'jm-mini-btn', title: '取消选中并重选其他区域',
                onClick: () => { setManageOpen(false); trigger('JunctionMarkings', 'deselectJunction'); }
              }, '重选')
            )
          ),
          switcherOpen && h('div', { className: 'jm-switcher' },
            h('input', {
              className: 'jm-input',
              value: searchQuery,
              placeholder: '搜索路口 / 路段名称...',
              onKeyDown: stop,
              onChange: e => setSearchQuery(e.target.value)
            }),
            h('div', { className: 'jm-switcher-list' }, renderSavedRegionsList())
          )
        )
      );

      if (expanding && !manageOpen) {
        bodyNodes.push(
          h('div', { key: 'hyb', className: 'jm-hybrid-banner' },
            h('span', null, '扩选联合模式：Shift+左键点击相邻路段或路口并入当前区（右键返回画线）'),
            h('button', { type: 'button', className: 'jm-mini-btn', onClick: () => trigger('JunctionMarkings', 'setMode', 1) }, '完成')
          )
        );
      }

      // Streamlined 4-Tab IMT Bar
      bodyNodes.push(
        h('div', { key: 'tabs', className: 'jm-tabs', role: 'tablist' },
          [
            { id: 'lines', label: `标线 (${curves.length})` },
            { id: 'fills', label: `填充 (${fillers.length})` },
            { id: 'symbols', label: `字标 (${symbols.length})` },
            { id: 'manage', label: '预设/存档' }
          ].map(t => h('button', {
            key: t.id, type: 'button', role: 'tab', 'aria-selected': activeTab === t.id,
            onClick: () => selectMainTab(t.id)
          }, t.label))
        )
      );
    }

    if (activeTab === 'lines') {
      const isTrim = mode === 3;
      const isBend = mode === 2;
      const isPick = mode === 1 && !!st.PickExistingMode;
      const isDraw = mode === 1 && !st.PickExistingMode;
      const isTrimErase = isTrim && st.TrimEraseMode !== false;
      const isSegStyle = isTrim && st.TrimEraseMode === false;

      const cat = LINE_CATS.find(c => c.id === lineCat) || LINE_CATS[0];
      const catItems = cat.items.filter(it => isSegStyle || !it.segOnly);
      const hex = colorHex(ls.Color);
      const isShutoFull = ls.Kind === 13 || ls.Kind === 14 || ls.Kind === 15 || ls.Kind === 17 || ls.Kind === 18;
      const isShoulderHatch = ls.Kind === 19;
      const isShutoBlock = ls.Kind === 13 || ls.Kind === 16;
      const isYieldBar = ls.Kind === 20 || ls.Kind === 21;
      const isDoubleLine = ls.Kind === 3 || ls.Kind === 4 || ls.Kind === 5 || ls.Kind === 6 || isYieldBar;
      const fromPct = Math.round((st.RuleFromT != null ? st.RuleFromT : 0) * 1000) / 10;
      const toPct = Math.round((st.RuleToT != null ? st.RuleToT : 1) * 1000) / 10;
      const patchRange = (fPct, tPct) => {
        const f = Math.max(0, Math.min(99.4, fPct)) / 100;
        const t = Math.max(f + 0.005, Math.min(1, tPct / 100));
        trigger('JunctionMarkings', 'setRuleRange', JSON.stringify({ FromT: +f.toFixed(4), ToT: +t.toFixed(4) }));
      };

      // Every way of choosing a line kind (card or category tab) goes through here, so each kind starts at sensible sizes
      const pickKind = kind => {
        const p = { Kind: kind };
        if (kind !== ls.Kind) {
          // These kinds carry their own sizes; do not leak them into the next kind
          if (ls.Kind === 11 || ls.Kind === 12 || ls.Kind === 20 || ls.Kind === 21) p.Width = 0.16;
          if (ls.Kind === 20 || ls.Kind === 21) { p.DashLength = 2.0; p.GapLength = 2.0; p.DoubleGap = 0.20; }
        }
        const cur = { ...ls, ...p };
        if (kind !== ls.Kind && kind === 11) p.Width = 0.40;
        else if (kind !== ls.Kind && (kind === 20 || kind === 21)) {
          p.Width = 0.20; p.DoubleGap = 0.20;
          if (kind === 21) { p.DashLength = 0.60; p.GapLength = 0.30; }
        }
        else if (kind === 13 || kind === 16) { p.Width = 0.42; p.DashLength = 0.90; p.GapLength = 1.05; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
        else if (kind === 14) { p.Width = 0.22; p.GapLength = 4.2; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; p.ArrowWidth = 0; }
        else if (kind === 15) { p.Width = 0.18; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
        else if (kind === 17) { p.Width = 0.38; p.GapLength = 1.45; p.SharkBase = 0.50; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
        else if (kind === 18) { p.Width = 0.34; p.GapLength = 1.65; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
        else if (kind === 19) { p.Width = 0.16; p.DashLength = 0.28; p.GapLength = 1.25; p.CrosswalkLength = 1.25; p.EndLaneWidth = 0; }
        else if (kind === 2 || kind === 4 || kind === 5 || kind === 6) {
          if ((cur.Width || 0.16) > 0.28) p.Width = 0.16;
          if ((cur.DashLength || 0) < 0.95) p.DashLength = 2.0;
          if ((cur.GapLength || 0) < 0.95) p.GapLength = 2.0;
        }
        else if (kind === 7) {
          if ((cur.Width || 0.16) < 0.25) p.Width = 0.36;
          if ((cur.DashLength || 0) < 1.2) p.DashLength = 2.0;
          if ((cur.GapLength || 0) < 1.2) p.GapLength = 2.0;
        }
        else if (kind === 12 && ls.Kind !== 12) { p.Width = 0.30; p.CurbHeight = 0.25; }
        else if (kind >= 1 && kind <= 7 && (cur.Width || 0.16) > 0.28) { p.Width = 0.16; }
        patchLine(p);
      };

      const selIdx = st.SelectedCurveId ? curves.findIndex(c => c.Id === st.SelectedCurveId) : -1;
      const hasSelCurve = selIdx >= 0 && !curves[selIdx].IsBoundary;
      const strokeN = st.SelectedStrokeCount || 0;

      // Same numbers as EmitShutoChevronLane: the auto arrow follows the space between the borders
      const arrowRoom = Math.max(0.9, (ls.CrosswalkLength || 3.2) - 2 * Math.max(0.08, Math.min(0.60, ls.Width || 0.16)));
      const arrowAuto = 2 * Math.min(arrowRoom * 0.36, 1.12);
      const isRumble = ls.Kind === 18;

      const hasFineTuneActive =
        (ls.Kind === 14 && (ls.ArrowWidth || 0) > 0.05) ||
        Math.abs(ls.LateralOffset || 0) > 0.005 ||
        (ls.EndLaneWidth || 0) > 0.05 ||
        fromPct > 0.1 || toPct < 99.9 ||
        !!ls.FlipSide || !!st.ShowSetbackAnchors || !!st.ShowDoubleLineAnchors;

      // Tuned values stay on the brush so players can keep drawing with them; say plainly what they do to the line.
      // Corridor strokes store their real start/end as a range and never inherit the brush range, so they are no "trim".
      const selC = hasSelCurve ? curves[selIdx] : null;
      const trimmed = (a, b) => a > 0.001 || b < 0.999;
      const selTrimmed = !!selC && !selC.StrokeGroupId && selC.RuleCount === 1 && trimmed(selC.FromT, selC.ToT);
      const brushTrimmed = !selTrimmed && isDraw && !st.IsRoadSegment && (!selC || selC.RuleCount > 1) && (fromPct > 0.1 || toPct < 99.9);
      const pct1 = v => `${Math.round(v * 1000) / 10}`;
      const tunedOffset = Math.abs(ls.LateralOffset || 0) > 0.005;
      const tunedTaper = (isShutoFull || isShoulderHatch) && (ls.EndLaneWidth || 0) > 0.05;
      const renderTuneBar = () => (selTrimmed || brushTrimmed || tunedOffset || tunedTaper) && h('div', { key: 'tunebar', className: 'jm-tunebar' },
        (selTrimmed || brushTrimmed) && h('div', { className: 'jm-tunebar-row' },
          h('span', { className: 'jm-tunebar-txt' }, selTrimmed
            ? `这条线只显示 ${pct1(selC.FromT)}% 到 ${pct1(selC.ToT)}% 这一段`
            : `新画的线只会显示 ${fromPct}% 到 ${toPct}% 这一段`),
          // Deselecting resets the brush range only; a selected line has to get its own range back
          h('button', {
            type: 'button',
            onClick: () => selTrimmed ? patchRange(0, 100) : trigger('JunctionMarkings', 'selectCurve', '')
          }, '恢复整条')
        ),
        tunedOffset && h('div', { className: 'jm-tunebar-item' },
          h('span', null, '横向位置偏移'),
          h('span', { className: 'jm-tunebar-val' }, `${ls.LateralOffset > 0 ? '+' : ''}${ls.LateralOffset.toFixed(2)} m`)
        ),
        tunedTaper && h('div', { className: 'jm-tunebar-item' },
          h('span', null, '终点渐变宽度'),
          h('span', { className: 'jm-tunebar-val' }, `${ls.EndLaneWidth.toFixed(2)} m`)
        )
      );

      const flipTitle = ls.Kind === 14 ? '反转 > 箭头方向'
        : ls.Kind === 15 ? '绘制两侧白边线'
        : ls.Kind === 16 ? '切换单边彩块侧'
        : ls.Kind === 19 ? '翻转路肩展开侧'
        : '反转非对称朝向';

      bodyNodes.push(
        // Sub-Tool Bar: Draw | Manual Adjust | Trim (X) | Pick
        h('div', { key: 'subtools', className: 'jm-subtools' },
          h('button', {
            type: 'button', 'aria-pressed': isDraw,
            onClick: () => { trigger('JunctionMarkings', 'setPickExistingMode', false); trigger('JunctionMarkings', 'setMode', 1); }
          }, PEN_ICON, '画线'),
          h('button', {
            type: 'button', 'aria-pressed': isBend,
            onClick: () => trigger('JunctionMarkings', 'setMode', 2)
          }, BEND_ICON, '手动调整'),
          h('button', {
            type: 'button', 'aria-pressed': isTrim,
            onClick: () => { trigger('JunctionMarkings', 'setTrimEraseMode', true); trigger('JunctionMarkings', 'setMode', 3); }
          }, TRIM_ICON, '剪切 (X)'),
          h('button', {
            type: 'button', 'aria-pressed': isPick,
            onClick: () => { trigger('JunctionMarkings', 'setMode', 1); trigger('JunctionMarkings', 'setPickExistingMode', !isPick); }
          }, PICK_ICON, '点选')
        ),

        // IMT-Style Top Pinned Element List (with color dots + hover map highlight!)
        h('div', { key: 'elist', className: 'jm-elist-box', onMouseLeave: clearHover },
          h('div', { className: 'jm-elist-head' },
            h('span', null, `本路口标线 (${curves.length}) · 悬停高亮地图`),
            h('button', {
              type: 'button', className: 'jm-mini-btn',
              onClick: () => { trigger('JunctionMarkings', 'selectCurve', ''); trigger('JunctionMarkings', 'setPickExistingMode', false); trigger('JunctionMarkings', 'setMode', 1); }
            }, '+ 画新线')
          ),
          curves.length === 0
            ? h('p', { className: 'jm-empty' }, '暂无标线，点击地图锚点开始绘制，或到「预设/存档」一键生成。')
            : h('div', { ref: elistRef, className: 'jm-elist-scroll' },
                (() => {
                  return curves.map((c, idx) => {
                    const isSel = c.Id === st.SelectedCurveId;
                    const segN = c.SegmentCount || 1;
                    const isWide = (c.Kind >= 13 && c.Kind <= 19) || c.Kind === 9 || c.Kind === 10;
                    const dimTxt = isWide ? `${(c.CrosswalkLength || 3.2).toFixed(2)}m` : `${Math.max(c.Kind === 11 ? 0.25 : 0, c.Width || 0.16).toFixed(2)}m`;
                    const label = segN > 1
                      ? `#${idx + 1} 连续涂装 (${segN}段)`
                      : `#${idx + 1} ${LINE_KIND_NAMES[c.Kind] || '标线'}`;
                    return h('div', {
                      key: c.Id, className: 'jm-erow', 'data-sel': isSel ? '1' : '0', 'data-hov': c.Id === pickHoverId ? '1' : '0',
                      onMouseEnter: () => setHover('curve', c.Id),
                      onClick: () => trigger('JunctionMarkings', 'selectCurve', c.Id)
                    },
                      h('span', { className: 'jm-edot', style: { background: colorHex(c.Color) } }),
                      h('span', { className: 'jm-ename' }, label),
                      isSel && !c.IsBoundary && h('span', { className: 'jm-ehint' }, '按 Delete 删除线段'),
                      h('span', { className: 'jm-emeta' }, dimTxt),
                      !c.IsBoundary && h('button', {
                        type: 'button', className: 'jm-iconbtn', title: segN > 1 ? '删除整条连续涂装' : '删除此标线',
                        onClick: e => { stop(e); clearHover(); trigger('JunctionMarkings', 'deleteCurve', c.Id); }
                      }, TRASH_ICON)
                    );
                  });
                })()
              )
        )
      );

      // Sub-mode contextual bar
      if (isTrim) {
        bodyNodes.push(
          h('div', { key: 'tmodes', className: 'jm-segbar' },
            h('button', {
              type: 'button', 'aria-pressed': isTrimErase,
              onClick: () => trigger('JunctionMarkings', 'setTrimEraseMode', true)
            }, '✂ CAD 剪切删除 (TRIM)'),
            h('button', {
              type: 'button', 'aria-pressed': isSegStyle,
              onClick: () => trigger('JunctionMarkings', 'setTrimEraseMode', false)
            }, '交点分段换线型')
          ),
          h('div', { key: 'thint', className: 'jm-statusline' },
            isTrimErase
              ? `已识别 ${st.IntersectionCount || 0} 处交点 · 左键切断红亮段，按住划过连切，Shift+左键自由打断`
              : `已识别 ${st.IntersectionCount || 0} 处交点 · 选择下方线型后单击两交点间子段换线`
          )
        );
      }

      if (isBend) {
        const lockTan = !!st.BendLockTangent;
        bodyNodes.push(
          h('div', { key: 'bcap', className: 'jm-caprow' },
            h(CapsuleToggle, {
              on: lockTan,
              title: '锁定切向',
              sub: lockTan ? 'C¹ 平滑锁定' : '360° 自由拖柄',
              icon: svgIcon(15, h('path', { d: 'M4 17Q12 5 20 17' })),
              onToggle: () => trigger('JunctionMarkings', 'setBendLockTangent', !lockTan)
            }),
            h(CapsuleToggle, {
              on: st.BendDetachEndpoint !== false,
              title: '独立挪端点',
              sub: st.BendDetachEndpoint !== false ? '只挪当前线' : '同步共用点',
              icon: svgIcon(15, h('circle', { cx: 7, cy: 12, r: 2.5 }), h('circle', { cx: 17, cy: 12, r: 2.5 })),
              onToggle: () => trigger('JunctionMarkings', 'setBendDetachEndpoint', st.BendDetachEndpoint === false)
            })
          ),
          h('div', { key: 'bacts', className: 'jm-quick' },
            h('button', { type: 'button', disabled: !hasSelCurve, 'aria-pressed': !!st.SelectedCurveIsStraight, onClick: () => trigger('JunctionMarkings', 'toggleCurveStraight') }, st.SelectedCurveIsStraight ? '切回曲线' : '一键拉直'),
            h('button', { type: 'button', disabled: !hasSelCurve, onClick: () => trigger('JunctionMarkings', 'splitCurveMidpoint') }, '中点加点'),
            h('button', { type: 'button', disabled: !hasSelCurve, onClick: () => trigger('JunctionMarkings', 'resetCurveHandles') }, '重置手柄'),
            h('button', { type: 'button', disabled: !st.HasJunction, onClick: () => trigger('JunctionMarkings', 'resetAnchorOffsets') }, `重置锚点${st.CalibratedAnchorCount > 0 ? ` (${st.CalibratedAnchorCount})` : ''}`)
          )
        );
      }

      // In-place status & quick curve actions bar
      if (!isTrimErase) {
        bodyNodes.push(
          h('div', { key: 'tbar', className: 'jm-targetbar', 'data-live': (hasSelCurve || isPick) ? '1' : '0' },
            h('span', null, isPick
              ? (hasSelCurve
                  ? (strokeN > 1 ? `点选连续涂装 (${strokeN}段)` : `点选已选中 #${selIdx + 1}`)
                  : '点选模式：单击路面任意标线选中（右键退出）')
              : hasSelCurve
                ? (strokeN > 1 ? `编辑连续涂装 (${strokeN}段同步)` : `正在编辑 #${selIdx + 1}`)
                : '画新线模式（点起点拉到终点；Alt+点选改已有线）'),
            hasSelCurve && !isBend && h('div', { style: { display: 'flex', alignItems: 'center', flexShrink: 0 } },
              h('button', { type: 'button', 'aria-pressed': !!st.SelectedCurveIsStraight, onClick: () => trigger('JunctionMarkings', 'toggleCurveStraight') }, st.SelectedCurveIsStraight ? '曲线' : '拉直'),
              h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'splitCurveMidpoint') }, '加点'),
              h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'setMode', 2) }, '手动调整'),
              h('button', { type: 'button', title: '取消选中当前标线', onClick: () => trigger('JunctionMarkings', 'selectCurve', '') }, '×')
            )
          ),
          renderTuneBar(),
          renderDoubleLineAlignBar()
        );
      }

      // Style picker + Swatches + Main Width + Prominent Fine-Tune Drawer (shown when not in pure CAD Trim Erase)
      if (!isTrimErase) {
        bodyNodes.push(
          h('div', { key: 'cats', className: 'jm-cattabs', role: 'tablist' },
            LINE_CATS.map(c => h('button', {
              key: c.id, type: 'button', role: 'tab', 'data-k': c.tone, 'aria-selected': lineCat === c.id,
              onClick: () => {
                setLineCat(c.id);
                const vis = c.items.filter(i => isSegStyle || !i.segOnly);
                if (vis.length > 0 && !vis.some(i => i.id === ls.Kind)) pickKind(vis[0].id);
              }
            }, c.label))
          ),
          lineCat === 'shuto' && h('div', { key: 'spres', className: 'jm-quick' },
            SHUTO_PRESETS.map(p => h('button', {
              key: p.id, type: 'button',
              onClick: () => trigger('JunctionMarkings', 'applyShutoPreset', p.id)
            }, p.label))
          ),
          h('div', { key: 'grid', className: 'jm-cardgrid' },
            catItems.map(it => h('button', {
              key: it.id, type: 'button', className: 'jm-stylecard', 'aria-pressed': ls.Kind === it.id,
              onClick: () => pickKind(it.id)
            },
              h('span', { className: 'jm-style-preview' }, linePreviewSvg(it.id, hex)),
              h('span', null, it.label)
            ))
          ),
          !isSegStyle && st.IsRoadSegment && (st.LanePathCount || 0) > 0 && isShutoFull && h('button', {
            key: 'paintall', type: 'button', className: 'jm-bigaction',
            onClick: () => trigger('JunctionMarkings', 'paintAllLanes')
          }, `一键涂装全部 ${st.LanePathCount} 条车道`),
          h(SwatchBar, { key: 'sw', label: '标准漆色', activeId: ls.Color, showShuto: true, onPick: c => patchLine({ Color: c }) }),
          // Primary Width Slider ALWAYS visible on first screen!
          (isShutoFull || isShoulderHatch)
            ? h(CompactSlider, {
                key: 'mw',
                label: isShoulderHatch ? '路肩宽度' : '车道铺装宽度',
                value: ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2),
                min: isShoulderHatch ? 0.35 : 1.4,
                max: isShoulderHatch ? 4.50 : 5.5,
                step: 0.05,
                homeValue: isShoulderHatch ? 1.25 : 3.2,
                format: v => `${v.toFixed(2)} m`,
                onChange: v => patchLine({ CrosswalkLength: v })
              })
            : (ls.Kind === 9 || ls.Kind === 10)
              ? h(CompactSlider, {
                  key: 'mw', label: '横道长度', value: ls.CrosswalkLength || 3.0, min: 1.5, max: 6.0, step: 0.1, homeValue: 3.0,
                  format: v => `${v.toFixed(1)} m`, onChange: v => patchLine({ CrosswalkLength: v })
                })
              : h(CompactSlider, {
                  key: 'mw', label: isShutoBlock ? '彩块宽度' : '单条线宽',
                  // Stop lines are never drawn thinner than 0.25 m
                  value: Math.max(ls.Kind === 11 ? 0.25 : 0, ls.Width || (isShutoBlock ? 0.42 : 0.16)),
                  min: isShutoBlock ? 0.24 : ls.Kind === 11 ? 0.25 : 0.08, max: 0.65, step: 0.01,
                  homeValue: isShutoBlock ? 0.42 : ls.Kind === 12 ? 0.30 : ls.Kind === 11 ? 0.40 : isYieldBar ? 0.20 : 0.16,
                  format: v => `${v.toFixed(2)} m`,
                  onChange: v => patchLine({ Width: v })
                }),
          ls.Kind === 12 && h(CompactSlider, {
            key: 'ch', label: '路缘高度', value: ls.CurbHeight || 0.12, min: 0.05, max: 1.0, step: 0.01, homeValue: 0.25,
            format: v => `${v.toFixed(2)} m`, onChange: v => patchLine({ CurbHeight: v })
          }),

          // Prominent High-Visibility Collapsible Fine-Tune Drawer!
          h('div', { key: 'adv', ref: advBoxRef, className: 'jm-adv-box' },
            h('button', { type: 'button', className: 'jm-adv-head', onClick: toggleAdv },
              h('span', { className: 'jm-adv-left' },
                h('span', { className: 'jm-adv-ic' }, TUNE_ICON),
                h('span', { className: 'jm-adv-txt' },
                  h('strong', null, '精细微调参数'),
                  h('small', null, '模板保存 / 横向偏移 / 终点渐变 / 0.2%裁剪 / 虚实间距')
                )
              ),
              h('span', { className: 'jm-adv-right' },
                hasFineTuneActive && h('span', { className: 'jm-adv-badge' }, '已微调'),
                h('span', { className: 'jm-adv-pill' }, advOpen ? '收起' : '展开', advOpen ? CHEV_UP : CHEV_DOWN)
              )
            ),
            advOpen && h('div', { className: 'jm-adv-body' },
              (() => {
                const templates = st.StyleTemplates || [];
                const formatTplTip = r => {
                  if (!r) return '';
                  const wide = (r.Kind >= 13 && r.Kind <= 19) || r.Kind === 9 || r.Kind === 10;
                  const parts = [tx(LINE_KIND_NAMES[r.Kind] || '标线')];
                  if (wide) {
                    const w0 = (r.CrosswalkLength || 3.2).toFixed(1);
                    parts.push(r.EndLaneWidth > 0.05 && Math.abs(r.EndLaneWidth - (r.CrosswalkLength || 3.2)) > 0.03
                      ? `${w0}→${r.EndLaneWidth.toFixed(1)}m`
                      : `${w0}m`);
                  } else {
                    parts.push(`${(r.Width || 0.16).toFixed(2)}m`);
                  }
                  if (r.Kind === 2 || r.Kind === 4 || r.Kind === 5 || r.Kind === 6 || r.Kind === 7 || r.Kind === 21)
                    parts.push(`${(r.DashLength || 2).toFixed(1)}/${(r.GapLength || 2).toFixed(1)}`);
                  else if (r.Kind === 3 || r.Kind === 20)
                    parts.push(`${(r.DoubleGap || 0.2).toFixed(2)}m`);
                  if (Math.abs(r.LateralOffset || 0) >= 0.01)
                    parts.push(`${r.LateralOffset > 0 ? '+' : ''}${r.LateralOffset.toFixed(2)}m`);
                  return parts.join(' · ');
                };
                // Lit chip = the sliders currently hold this template's values; the "applied" toast is often scrolled out of view
                const sameStyle = t => !!t && t.Kind === ls.Kind && (t.Kind !== 12 || Math.abs((t.CurbHeight || 0) - (ls.CurbHeight || 0)) < 0.005) && t.Color === ls.Color && !!t.FlipSide === !!ls.FlipSide &&
                  ['Width', 'DashLength', 'GapLength', 'DoubleGap', 'CrosswalkLength', 'EndLaneWidth', 'LateralOffset', 'ArrowWidth']
                    .every(k => Math.abs((t[k] || 0) - (ls[k] || 0)) < 0.005);
                const commitSaveTpl = () => {
                  trigger('JunctionMarkings', 'saveStyleTemplate', tplName);
                  setTplName('');
                };
                const commitRenameTpl = () => {
                  if (!tplRenameId) return;
                  if (tplRenameDraft.trim())
                    trigger('JunctionMarkings', 'renameStyleTemplate', JSON.stringify({ Id: tplRenameId, Name: tplRenameDraft.trim() }));
                  setTplRenameId('');
                  setTplRenameDraft('');
                };
                return h('div', { className: 'jm-recent-box' },
                  h('div', { className: 'jm-recent-head' },
                    h('span', null, `模板保存 (${templates.length})`),
                    h('span', { style: { fontWeight: 500, opacity: 0.78 } }, '跨存档永久复用')
                  ),
                  h('div', { className: 'jm-tpl-bar' },
                    h('input', {
                      className: 'jm-tpl-input',
                      value: tplName,
                      placeholder: '输入模板名（如：高速粗虚线）',
                      onKeyDown: e => {
                        e.stopPropagation();
                        if (e.key === 'Enter') commitSaveTpl();
                      },
                      onChange: e => setTplName(e.target.value)
                    }),
                    h('button', { type: 'button', className: 'jm-tpl-save', onClick: commitSaveTpl }, '保存当前')
                  ),
                  templates.length === 0
                    ? h('p', { className: 'jm-recent-empty' }, '调好标线参数后输入名称点「保存当前」，即可随时一键套用')
                    : h('div', { className: 'jm-recent-chips' },
                        templates.map(tpl => h('div', { key: tpl.Id, className: 'jm-tpl-chip', 'data-on': sameStyle(tpl.Style) ? '1' : '0' },
                          h('button', {
                            type: 'button', className: 'jm-tpl-main',
                            title: formatTplTip(tpl.Style),
                            onClick: () => trigger('JunctionMarkings', 'applyStyleTemplate', tpl.Id)
                          },
                            h('span', { className: 'jm-rchip-dot', style: { background: colorHex(tpl.Style?.Color ?? 0) } }),
                            createElement('span', { className: 'jm-tpl-name' }, tpl.Name || '模板')
                          ),
                          h('button', {
                            type: 'button', className: 'jm-tpl-act', title: '重命名模板',
                            onClick: () => { setTplRenameId(tpl.Id); setTplRenameDraft(tpl.Name || ''); }
                          }, svgIcon(10, h('path', { d: 'M16.5 3.5l4 4L7 21H3v-4L16.5 3.5z' }))),
                          h('button', {
                            type: 'button', className: 'jm-tpl-act', 'data-del': '1', title: '删除此模板',
                            onClick: () => {
                              if (tplRenameId === tpl.Id) setTplRenameId('');
                              trigger('JunctionMarkings', 'deleteStyleTemplate', tpl.Id);
                            }
                          }, '×')
                        ))
                      ),
                  tplRenameId && h('div', { className: 'jm-tpl-bar', style: { marginTop: '5rem', marginBottom: 0 } },
                    h('input', {
                      className: 'jm-tpl-input',
                      value: tplRenameDraft,
                      placeholder: '输入新的模板名称',
                      onKeyDown: e => {
                        e.stopPropagation();
                        if (e.key === 'Enter') commitRenameTpl();
                        else if (e.key === 'Escape') { setTplRenameId(''); setTplRenameDraft(''); }
                      },
                      onChange: e => setTplRenameDraft(e.target.value)
                    }),
                    h('button', { type: 'button', className: 'jm-tpl-save', onClick: commitRenameTpl }, '确定'),
                    h('button', {
                      type: 'button', className: 'jm-mini-btn', style: { marginLeft: '4rem' },
                      onClick: () => { setTplRenameId(''); setTplRenameDraft(''); }
                    }, '取消')
                  )
                );
              })(),
              (isShutoFull || isShoulderHatch) && h(CompactSlider, {
                label: '终点渐变宽度',
                value: ls.EndLaneWidth > 0.05 ? ls.EndLaneWidth : (ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2)),
                min: isShoulderHatch ? 0.35 : 1.4,
                max: isShoulderHatch ? 4.50 : 5.5,
                step: 0.05,
                homeValue: ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2),
                format: v => (ls.EndLaneWidth <= 0.05 || Math.abs(v - (ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2))) < 0.03) ? '同起点' : `${v.toFixed(2)} m`,
                onChange: v => {
                  const baseW = ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2);
                  patchLine({ EndLaneWidth: Math.abs(v - baseW) < 0.03 ? 0 : v });
                }
              }),
              h(CompactSlider, {
                label: '横向位置偏移',
                value: +(ls.LateralOffset || 0).toFixed(2), min: -3.0, max: 3.0, step: 0.05, homeValue: 0,
                format: v => Math.abs(v) < 0.005 ? '居中' : `${v > 0 ? '+' : ''}${v.toFixed(2)} m`,
                onChange: v => patchLine({ LateralOffset: Math.abs(v) < 0.005 ? 0 : +v.toFixed(2) })
              }),
              (isShutoFull || isShoulderHatch) && h(CompactSlider, {
                label: isShutoBlock ? '彩块宽度' : isRumble ? '震荡条粗细' : '边线/条宽',
                // Rumble bars under 0.20 m are drawn with the 0.34 m default, so the slider must not offer them
                value: isRumble ? (ls.Width >= 0.20 ? ls.Width : 0.34) : (ls.Width || (isShutoBlock ? 0.42 : 0.16)),
                min: isRumble ? 0.20 : 0.08, max: isRumble ? 0.60 : 0.65, step: 0.01, homeValue: isShutoBlock ? 0.42 : isRumble ? 0.34 : 0.16,
                format: v => `${v.toFixed(2)} m`, onChange: v => patchLine({ Width: v })
              }),
              (isShutoBlock || isShoulderHatch) && h(CompactSlider, {
                label: isShoulderHatch ? '斜纹条宽' : '彩块长度',
                value: isShoulderHatch ? (ls.DashLength <= 0.90 && ls.DashLength >= 0.10 ? ls.DashLength : 0.28) : (ls.DashLength <= 2.2 ? (ls.DashLength || 0.90) : 0.90),
                min: isShoulderHatch ? 0.10 : 0.40, max: isShoulderHatch ? 0.80 : 2.20, step: isShoulderHatch ? 0.02 : 0.05,
                homeValue: isShoulderHatch ? 0.28 : 0.90,
                format: v => `${v.toFixed(2)} m`, onChange: v => patchLine({ DashLength: v })
              }),
              ls.Kind === 14 && h(CompactSlider, {
                label: '箭头宽度',
                value: ls.ArrowWidth > 0.05 ? Math.min(ls.ArrowWidth, arrowRoom) : arrowAuto,
                min: 0.60, max: arrowRoom, step: 0.05, homeValue: arrowAuto,
                format: v => Math.abs(v - arrowAuto) < 0.02 ? '自动' : `${v.toFixed(2)} m`,
                onChange: v => patchLine({ ArrowWidth: Math.abs(v - arrowAuto) < 0.02 ? 0 : v })
              }),
              (ls.Kind === 13 || ls.Kind === 14 || ls.Kind === 16 || ls.Kind === 17 || ls.Kind === 18 || isShoulderHatch) && h(CompactSlider, {
                label: ls.Kind === 14 ? '箭头间距' : isRumble ? '震荡条间距' : '彩块/斜纹间距',
                value: ls.GapLength || (ls.Kind === 14 ? 4.2 : isRumble ? 1.65 : isShoulderHatch ? 1.25 : 1.05),
                min: ls.Kind === 14 ? 2.0 : isRumble ? 0.85 : 0.55, max: ls.Kind === 14 ? 9.0 : 4.00, step: ls.Kind === 14 ? 0.20 : 0.05,
                homeValue: ls.Kind === 14 ? 4.2 : isRumble ? 1.65 : (isShoulderHatch ? 1.25 : 1.05),
                format: v => `${v.toFixed(2)} m`, onChange: v => patchLine({ GapLength: v })
              }),
              (ls.Kind === 2 || ls.Kind === 4 || ls.Kind === 5 || ls.Kind === 6 || ls.Kind === 7 || ls.Kind === 21) && h('div', null,
                h(CompactSlider, { label: '虚线段长', value: ls.DashLength || 2.0, min: 0.30, max: 6.00, step: 0.10, homeValue: ls.Kind === 21 ? 0.6 : 2.0, format: v => `${v.toFixed(2)} m`, onChange: v => patchLine({ DashLength: v }) }),
                h(CompactSlider, { label: '虚线间隔', value: ls.GapLength || 2.0, min: 0.30, max: 8.00, step: 0.10, homeValue: ls.Kind === 21 ? 0.3 : 2.0, format: v => `${v.toFixed(2)} m`, onChange: v => patchLine({ GapLength: v }) })
              ),
              isDoubleLine && h(CompactSlider, {
                label: '双线内间距', value: ls.DoubleGap != null ? ls.DoubleGap : 0.20, min: 0.06, max: 0.45, step: 0.01, homeValue: 0.20,
                format: v => `${v.toFixed(2)} m`, onChange: v => patchLine({ DoubleGap: v })
              }),
              !isSegStyle && h('div', null,
                h(CompactSlider, { label: '起点裁剪', value: fromPct, min: 0, max: 99.4, step: 0.2, homeValue: 0, format: v => `${v.toFixed(1)}%`, onChange: v => patchRange(v, Math.max(v + 0.6, toPct)) }),
                h(CompactSlider, { label: '终点裁剪', value: toPct, min: 0.6, max: 100, step: 0.2, homeValue: 100, format: v => `${v.toFixed(1)}%`, onChange: v => patchRange(Math.min(fromPct, v - 0.6), v) })
              ),
              h('div', { className: 'jm-quick', style: { marginTop: '5rem' } },
                h('button', { type: 'button', 'aria-pressed': !!ls.FlipSide, onClick: () => patchLine({ FlipSide: !ls.FlipSide }) }, flipTitle),
                !st.IsRoadSegment && h('button', { type: 'button', 'aria-pressed': !!st.ShowSetbackAnchors, onClick: () => trigger('JunctionMarkings', 'setShowSetbackAnchors', !st.ShowSetbackAnchors) }, '退后 8m 延伸锚点'),
                h('button', { type: 'button', 'aria-pressed': !!st.ShowDoubleLineAnchors, onClick: () => trigger('JunctionMarkings', 'setShowDoubleLineAnchors', !st.ShowDoubleLineAnchors) }, '常显双黄线左右锚点')
              )
            )
          )
        );
      } else {
        bodyNodes.push(
          h('div', { key: 'tundo', className: 'jm-quick' },
            h('button', { type: 'button', disabled: !st.CanUndo, onClick: () => trigger('JunctionMarkings', 'undo') }, '撤销上一刀 (Ctrl+Z)'),
            h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'setMode', 1) }, '返回画线'),
            h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'setMode', 4) }, '去填导流岛 ›')
          )
        );
      }
    } else if (activeTab === 'fills') {
      const freePoly = !!st.FreePolyFillMode;
      const fpCount = st.FreePolyVertexCount || 0;
      bodyNodes.push(
        h('div', { key: 'fmodes', className: 'jm-segbar' },
          h('button', {
            type: 'button', 'aria-pressed': !freePoly,
            onClick: () => trigger('JunctionMarkings', 'setFreePolyFillMode', false)
          }, `自动拾取封闭区域 (${st.FaceCount || 0})`),
          h('button', {
            type: 'button', 'aria-pressed': freePoly,
            onClick: () => trigger('JunctionMarkings', 'setFreePolyFillMode', true)
          }, '手动选定区域')
        ),
        freePoly && h('div', { key: 'fpbar', className: 'jm-quick' },
          h('button', { type: 'button', disabled: fpCount < 3, onClick: () => trigger('JunctionMarkings', 'commitFreePolyFill') }, `完成填充 (${fpCount}角 · 右键/Enter)`),
          h('button', { type: 'button', disabled: fpCount === 0, onClick: () => trigger('JunctionMarkings', 'popFreePolyPoint') }, '撤回上一点'),
          h('button', { type: 'button', disabled: fpCount === 0, onClick: () => trigger('JunctionMarkings', 'clearFreePolyFill') }, '清空重画')
        ),
        // Top Pinned Fillers List with color dot & hover highlight
        h('div', { key: 'flistbox', className: 'jm-elist-box', onMouseLeave: clearHover },
          h('div', { className: 'jm-elist-head' },
            h('span', null, `本路口填充 (${fillers.length}) · 悬停高亮地图`),
            h('span', null, freePoly ? `已点 ${fpCount} 角` : `识别 ${st.FaceCount || 0} 闭合区`)
          ),
          fillers.length === 0
            ? h('p', { className: 'jm-empty' }, freePoly ? '依次点选缺口各角，点回黄圈起点或右键即刻填充。' : '将鼠标移到曲线围成的封闭区域内单击即可填充。')
            : h('div', { ref: elistRef, className: 'jm-elist-scroll' },
                (() => {
                  return fillers.map((f, idx) => h('div', {
                    key: f.Id, className: 'jm-erow', 'data-sel': f.Id === st.SelectedFillerId ? '1' : '0',
                    onMouseEnter: () => setHover('filler', f.Id),
                    onClick: () => trigger('JunctionMarkings', 'selectFiller', f.Id)
                  },
                    h('span', { className: 'jm-edot', style: { background: colorHex(f.Color) } }),
                    h('span', { className: 'jm-ename' }, `#${idx + 1} ${FILL_KIND_NAMES[f.Kind] || '填充区'}`),
                    h('span', { className: 'jm-emeta' }, `${Math.round(f.AngleDeg || 0)}°`),
                    h('button', {
                      type: 'button', className: 'jm-iconbtn', title: '删除此填充',
                      onClick: e => { stop(e); clearHover(); trigger('JunctionMarkings', 'deleteFiller', f.Id); }
                    }, TRASH_ICON)
                  ));
                })()
              ),
          fillers.length > 0 && !freePoly && h('p', { className: 'jm-empty' }, '按住 Shift 点相邻的空白区域，可并入选中的填充，当作一个整体调整。')
        ),
        h('div', { key: 'fcats', className: 'jm-cattabs', role: 'tablist' },
          FILL_TYPES.map(f => h('button', {
            key: f.id, type: 'button', role: 'tab', 'data-k': f.tone, 'aria-selected': fb.Kind === f.id,
            onClick: () => patchFill({ Kind: f.id })
          }, f.label))
        ),
        h('div', { key: 'fpres', className: 'jm-quick' },
          h('button', { type: 'button', onClick: () => patchFill({ Kind: 3, StripeWidth: 0.12, StripeSpacing: 1.15, AngleDeg: 45, DrawBorder: true, BorderWidth: 0.14 }) }, '细密菱形网'),
          h('button', { type: 'button', onClick: () => patchFill({ Kind: 1, StripeWidth: 0.14, StripeSpacing: 0.90, AngleDeg: 45, DrawBorder: true, BorderWidth: 0.15 }) }, '细斜纹导流'),
          h('button', { type: 'button', onClick: () => patchFill({ Kind: 1, StripeWidth: 0.40, StripeSpacing: 0.95, AngleDeg: 45, DrawBorder: true, BorderWidth: 0.18 }) }, '粗斜纹导流'),
          fb.Kind !== 0 && h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'autoAlignFiller') }, '自动对准尖角'),
          fb.Kind !== 0 && h('button', { type: 'button', onClick: () => patchFill({ AngleDeg: (Math.round(fb.AngleDeg || 0) + 180) % 360 }) }, '反向 180°')
        ),
        h(SwatchBar, { key: 'fsw', label: '填充标准色', activeId: fb.Color, showShuto: true, onPick: c => patchFill({ Color: c, BorderColor: c }) }),
        fb.Kind !== 0 && h(CompactSlider, {
          key: 'fang', label: fb.Kind === 2 ? 'V 型尖端朝向' : '条纹角度',
          value: ((Math.round(fb.AngleDeg || 45) % 360) + 360) % 360, min: 0, max: 359, step: 1, homeValue: 45,
          format: v => `${Math.round(v)}°`, onChange: v => patchFill({ AngleDeg: v })
        }),
        fb.Kind !== 0 && h(CompactSlider, {
          key: 'fswd', label: '条纹线宽', value: fb.StripeWidth || 0.40, min: 0.06, max: 0.60, step: 0.02, homeValue: 0.14,
          format: v => `${v.toFixed(2)} m`, onChange: v => patchFill({ StripeWidth: v })
        }),
        fb.Kind !== 0 && h(CompactSlider, {
          key: 'fspc', label: '条纹间距', value: fb.StripeSpacing || 0.95, min: 0.45, max: 2.60, step: 0.05, homeValue: 1.15,
          format: v => `${v.toFixed(2)} m`, onChange: v => patchFill({ StripeSpacing: v })
        }),
        h('div', { key: 'fbdr', className: 'jm-caprow' },
          h(CapsuleToggle, {
            on: !!fb.DrawBorder, title: '绘制外圈实线边框',
            sub: fb.DrawBorder ? `宽 ${(fb.BorderWidth || 0.16).toFixed(2)}m` : '仅内部条纹',
            icon: svgIcon(15, h('polygon', { points: '12,4 20,19 4,19' })),
            onToggle: () => patchFill({ DrawBorder: !fb.DrawBorder })
          })
        ),
        fb.DrawBorder && h(CompactSlider, {
          key: 'fbwd', label: '外框线宽', value: fb.BorderWidth || 0.16, min: 0.08, max: 0.40, step: 0.02, homeValue: 0.14,
          format: v => `${v.toFixed(2)} m`, onChange: v => patchFill({ BorderWidth: v })
        }),
        h(CompactSlider, {
          key: 'fhof', label: '高架防沉底', value: +(fb.HeightOffset || 0).toFixed(3), min: 0, max: 0.15, step: 0.005, homeValue: 0,
          format: v => v <= 0.001 ? '自动' : `+${(v * 100).toFixed(1)}cm`,
          onChange: v => patchFill({ HeightOffset: +v.toFixed(3) })
        })
      );
    } else if (activeTab === 'symbols') {
      const cat = SYMBOL_CATS.find(c => c.id === symCat) || SYMBOL_CATS[0];
      const hex = colorHex(sb.Color);
      bodyNodes.push(
        h('div', { key: 'slistbox', className: 'jm-elist-box', onMouseLeave: clearHover },
          h('div', { className: 'jm-elist-head' },
            h('span', null, `本路口字标 (${symbols.length}) · 悬停高亮地图`),
            h('span', null, '[ / ] 旋转')
          ),
          symbols.length === 0
            ? h('p', { className: 'jm-empty' }, '暂无已放置符号。直接在路面单击放置，按 [ / ] 调整角度。')
            : h('div', { className: 'jm-elist-scroll' },
                symbols.map((s, idx) => h('div', {
                  key: s.Id, className: 'jm-erow',
                  onMouseEnter: () => setHover('symbol', s.Id)
                },
                  h('span', { className: 'jm-edot', style: { background: colorHex(s.Color) } }),
                  h('span', { className: 'jm-ename' }, `#${idx + 1} ${s.Kind === 12 ? `文字 "${s.Text || 'BUS'}"` : (SYMBOL_KIND_NAMES[s.Kind] || '符号')}`),
                  h('button', {
                    type: 'button', className: 'jm-iconbtn', title: '删除此符号',
                    onClick: e => { stop(e); clearHover(); trigger('JunctionMarkings', 'deleteSymbol', s.Id); }
                  }, TRASH_ICON)
                ))
              )
        ),
        h('div', { key: 'scats', className: 'jm-cattabs', role: 'tablist' },
          SYMBOL_CATS.map(c => h('button', {
            key: c.id, type: 'button', role: 'tab', 'data-k': c.tone, 'aria-selected': symCat === c.id,
            onClick: () => { setSymCat(c.id); pickSym(c.items[0].id); }
          }, c.label))
        ),
        symCat === 'text'
          ? h('div', { key: 'stbox', style: { marginBottom: '6rem' } },
              h('input', {
                className: 'jm-input', value: sb.Text || '', placeholder: '支持中日英文字，如 止まれ / 徐行 / 合流注意 / BUS',
                onKeyDown: stop, onChange: e => pickSym(12, { Text: e.target.value })
              }),
              h('div', { className: 'jm-quick' },
                ['止まれ', '徐行', '合流注意', '速度落せ', '出口', '湾岸線', 'BUS', 'STOP', 'SLOW', '停', '慢', '60'].map(w => createElement('button', {
                  key: w, type: 'button', 'aria-pressed': sb.Text === w,
                  onClick: () => pickSym(12, { Text: w })
                }, w))
              )
            )
          : h('div', { key: 'sgrid', className: 'jm-cardgrid' },
              cat.items.map(it => h('button', {
                key: it.id, type: 'button', className: 'jm-stylecard', 'aria-pressed': sb.Kind === it.id,
                onClick: () => pickSym(it.id)
              },
                h('span', { className: 'jm-style-preview' }, symPreviewSvg(it.id, hex)),
                h('span', null, it.label)
              ))
            ),
        h(SwatchBar, { key: 'ssw', label: '符号标准色', activeId: sb.Color, showShuto: true, onPick: c => patchSym({ Color: c }) }),
        h('div', { key: 'srot', className: 'jm-quick' },
          h('button', { type: 'button', onClick: () => patchSym({ YawOffsetDeg: (((sb.YawOffsetDeg || 0) - 15) + 360) % 360 }) }, '左转 15°'),
          h('button', { type: 'button', onClick: () => patchSym({ YawOffsetDeg: ((sb.YawOffsetDeg || 0) + 15) % 360 }) }, '右转 15°'),
          h('button', { type: 'button', onClick: () => patchSym({ YawOffsetDeg: ((sb.YawOffsetDeg || 0) + 180) % 360 }) }, '反向 180°'),
          h('button', { type: 'button', 'aria-pressed': Math.abs(sb.YawOffsetDeg || 0) < 1, onClick: () => patchSym({ YawOffsetDeg: 0 }) }, `顺车道 (${Math.round(sb.YawOffsetDeg || 0)}°)`)
        ),
        h(CompactSlider, {
          key: 'srep', label: '路段等分数量', value: Math.max(1, Math.min(10, Math.round(sb.RepeatCount || 1))),
          min: 1, max: 10, step: 1, homeValue: 1,
          format: v => Math.round(v) <= 1 ? '单枚' : `等分 ${Math.round(v)} 个`,
          onChange: v => patchSym({ RepeatCount: Math.max(1, Math.min(10, Math.round(v))) })
        }),
        h(CompactSlider, {
          key: 'ssz', label: '符号 / 标字长度', value: sb.Length || 3.5, min: 1.5, max: 6.5, step: 0.25, homeValue: 3.5,
          format: v => `${v.toFixed(1)} m`, onChange: v => patchSym({ Length: v, Width: symWidth(v, isArrowSym(sb.Kind) && Math.abs(symRatio - 1) > 0.025 ? symRatio : 1) })
        }),
        isArrowSym(sb.Kind) && h(CompactSlider, {
          key: 'swd', label: '箭头宽度', value: Math.round(symRatio * 20) * 5, min: 50, max: 200, step: 5, homeValue: 100,
          format: v => Math.abs(v - 100) < 2.5 ? '自动' : `${Math.round(v)}%`,
          onChange: v => patchSym({ Width: symWidth(sb.Length || 3.5, v / 100) })
        })
      );
    } else {
      // Manage / Skeleton / Storage & Recovery Tab
      bodyNodes.push(
        !st.HasJunction && h('div', { key: 'bk', style: { marginBottom: '6rem' } },
          h('button', { type: 'button', className: 'jm-mini-btn', style: { marginLeft: 0 }, onClick: () => setManageOpen(false) }, '‹ 返回路口列表')
        ),
        st.HasJunction && !st.IsRoadSegment && h('button', { key: 'skel', type: 'button', className: 'jm-bigaction', onClick: () => trigger('JunctionMarkings', 'autoSkeleton') },
          svgIcon(15, h('path', { d: 'M12 3v18M3 12h18M6.5 6.5l11 11' })),
          '一键生成标线（斑马线 / 环线 / 导流岛）'
        ),
        st.HasJunction && h('div', { key: 'macts', className: 'jm-quick' },
          h('button', { type: 'button', onClick: () => startRename('mgr:' + st.JunctionKey, st.CustomName || st.DisplayName || '') }, '改名'),
          h('button', { type: 'button', className: 'jm-danger', onClick: () => trigger('JunctionMarkings', 'clearActiveJunction') }, '清空当前区域')
        ),
        st.HasJunction && renameKey === ('mgr:' + st.JunctionKey) && renderRenameBox(st.JunctionKey, st.AutoName),
        h('div', { key: 'decal', className: 'jm-caprow' },
          h(CapsuleToggle, {
            on: !!st.AcceptDecals,
            title: '污渍贴花盖在标线上',
            sub: st.AcceptDecals ? '未隐藏的原版线也会盖上来' : '标线不受贴花影响',
            icon: svgIcon(15, h('path', { d: 'M4 18h16' }), h('circle', { cx: 9, cy: 11, r: 3 }), h('circle', { cx: 16, cy: 8, r: 1.8 })),
            onToggle: () => trigger('JunctionMarkings', 'setAcceptDecals', !st.AcceptDecals)
          })
        ),
        h('div', { key: 'sinfo', className: 'jm-statusline' }, `共 ${st.TotalJunctions || 0} 处已配置 · ${st.SaveStatus || 'ModsData 独立外置存储（零存档污染）'}`),
        h('button', { key: 'save', type: 'button', className: 'jm-bigaction', onClick: () => trigger('JunctionMarkings', 'saveNow') }, '立即保存当前城市外置画线数据'),
        h('div', { key: 'jlh', className: 'jm-listhead' }, h('span', null, '当前路口 JSON 导入 / 导出')),
        !st.HasJunction && h('p', { key: 'jneed', className: 'jm-empty' }, '先选中一个路口或路段，才能导出或导入 JSON。'),
        st.HasJunction && h('textarea', {
          key: 'ta', className: 'jm-textarea',
          value: importText || exportedJson || '',
          onKeyDown: stop,
          onChange: e => setImportText(e.target.value),
          placeholder: '选中路口后点击下方「导出」或粘贴 JSON 配置...'
        }),
        st.HasJunction && h('div', { key: 'jact', className: 'jm-quick' },
          h('button', { type: 'button', disabled: !st.HasJunction, onClick: () => { setImportText(''); trigger('JunctionMarkings', 'exportJson'); } }, '导出当前路口 JSON'),
          h('button', { type: 'button', 'aria-pressed': true, disabled: !st.HasJunction, onClick: () => trigger('JunctionMarkings', 'importJson', importText || exportedJson || '') }, '应用 JSON 到当前路口')
        ),
        h('div', { key: 'rlh', className: 'jm-listhead' }, h('span', null, '原版安全还原与语言')),
        h('div', { key: 'rrow', className: 'jm-quick' },
          h('button', { type: 'button', className: 'jm-danger', onClick: () => trigger('JunctionMarkings', 'restoreAllVanilla') }, '恢复全城所有原版标线与箭头'),
          h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'exportLangTemplate') }, '导出翻译模板'),
          h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'openLangFolder') }, '打开语言文件夹'),
          h('button', { type: 'button', onClick: () => setManualWelcome(true) }, '查看 v0.3.0 更新日志')
        ),
        h('div', { key: 'help' },
          h('button', { type: 'button', className: 'jm-fold', onClick: () => setFoldOpen(v => !v) }, '快捷操作说明', h('span', null, foldOpen ? CHEV_UP : CHEV_DOWN)),
          foldOpen && h('div', { className: 'jm-reveal' },
            h('p', null, '• 点顶部「+ 扩选」后按住 Shift+左键，可把路口与相邻路段合并为一个联合区域跨接缝画线与导流填充。'),
            h('p', null, '• 鼠标悬停列表任意标线/填充/字标，3D 地图上对应元素即时金光高亮；点击即可原地微调。'),
            h('p', null, '• 快捷键：X 剪切模式，H 隐藏辅助线，[ / ] 旋转字标，Ctrl+Z / Ctrl+Y 撤销重做，Delete 删除，Esc 关闭。')
          )
        )
      );
    }
  }

  const shellPosStyle = position
    ? { left: position.x + 'px', top: position.y + 'px', maxHeight: 'calc(100vh - ' + (position.y + 12) + 'px)' }
    : { left: '12px', top: dock.top + 'px', maxHeight: Math.max(280, dock.bottom - dock.top) + 'px' };

  return h('div', { className: 'jm-root' + (theme === 'vanilla' ? ' jm-theme-vanilla' : '') },
    h('style', null, STYLES),
    showWelcome && h(WelcomeModal, { onDismiss: dismissWelcome }),
    h('div', {
      ref: panelRef, className: 'jm-shell', role: 'dialog', 'aria-label': '交通标线画家',
      style: shellPosStyle, onMouseDown: stop, onMouseUp: stop, onClick: stop
    },
      h('div', { className: 'jm-header', onMouseDown: startDrag },
        h('div', { className: 'jm-brand' },
          h('div', { className: 'jm-brand-icon' }, h('img', { src: ICON_SRC, alt: '' })),
          h('strong', { className: 'jm-brand-title' }, '交通标线画家'),
          h('span', { className: 'jm-ver' }, `v${st.Version || WELCOME_VERSION}`)
        ),
        h('div', { className: 'jm-header-right', onMouseDown: stop },
          h('button', {
            type: 'button', className: 'jm-hdr-btn',
            title: st.HideGuides ? '恢复显示锚点与辅助线 (H)' : '隐藏全部锚点与辅助线预览 (H)',
            'aria-pressed': !!st.HideGuides,
            disabled: !st.HasJunction,
            onClick: () => trigger('JunctionMarkings', 'toggleHideGuides')
          }, st.HideGuides ? EYE_OFF_ICON : EYE_ICON),
          // Cohtml never shows title attributes. The wrapper keeps the tip working while the button is disabled.
          h(Tooltip, { tooltip: 'Ctrl+Z', delayTime: 0, hideOnInteraction: false },
            h('div', { style: { display: 'flex' } },
              h('button', { type: 'button', className: 'jm-hdr-btn', 'aria-label': '撤销 (Ctrl+Z)', disabled: !st.CanUndo, onClick: () => trigger('JunctionMarkings', 'undo') }, UNDO_ICON)
            )
          ),
          h('button', { type: 'button', className: 'jm-hdr-btn', title: '重做 (Ctrl+Y)', disabled: !st.CanRedo, onClick: () => trigger('JunctionMarkings', 'redo') }, REDO_ICON),
          h('div', { className: 'jm-themeswitch', role: 'group', 'aria-label': '面板配色' },
            [['candy', '糖果'], ['vanilla', '深色']].map(([k, n]) =>
              h('button', { key: k, type: 'button', 'aria-pressed': theme === k, onClick: pickTheme(k) }, h('i', { 'data-k': k }), n))
          ),
          h('button', { type: 'button', className: 'jm-hdr-btn', title: '关闭 (Esc)', onClick: () => trigger('JunctionMarkings', 'toggleTool') }, '×')
        )
      ),
      h('div', { ref: mainScrollRef, className: 'jm-main' },
        st.Toast && (st.HasJunction || manageOpen) && h('div', { className: 'jm-toast' }, st.Toast),
        ...bodyNodes
      )
    )
  );
}

export default function register(moduleRegistry) {
  moduleRegistry.append('GameTopLeft', ToolbarButton);
  moduleRegistry.append('Game', StudioPanel);
}
export const hasCSS = false;

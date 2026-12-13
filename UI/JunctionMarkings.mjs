const React = window.React;
const { useState, useEffect, useRef } = React;
const { bindValue, useValue, trigger } = window['cs2/api'];
const { FloatingButton, Tooltip } = window['cs2/ui'];

const state$ = bindValue('JunctionMarkings', 'state', '{}');
const strings$ = bindValue('JunctionMarkings', 'strings', '{}');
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
    id: 'basic', tone: 'peach', label: '基础标线',
    items: [
      { id: 1, label: '单实线' },
      { id: 2, label: '单虚线' },
      { id: 3, label: '双实线' },
      { id: 5, label: '实虚线' },
      { id: 7, label: '粗虚线' },
      { id: 11, label: '停止线' }
    ]
  },
  {
    id: 'shuto', tone: 'lime', label: '首都高/路段',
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
    id: 'crossing', tone: 'lemon', label: '让行过街',
    items: [
      { id: 8, label: '鲨鱼齿让行' },
      { id: 9, label: '斑马线' },
      { id: 10, label: '非机动横道' }
    ]
  },
  {
    id: 'curb', tone: 'mint', label: '立体路缘',
    items: [
      { id: 12, label: '3D 矮路缘' },
      { id: 0, label: '留空此分段', segOnly: true }
    ]
  }
];

const LINE_KIND_NAMES = {
  0: '空白', 1: '单实线', 2: '单虚线', 3: '双实线', 4: '双虚线',
  5: '实虚线', 6: '虚实线', 7: '粗虚线', 8: '鲨鱼齿', 9: '斑马线',
  10: '非机动横道', 11: '停止线', 12: '3D 矮路缘',
  13: '首都高双边彩块', 14: '彩底白边 >', 15: '整车道纯色带',
  16: '单边彩块线', 17: '纵向减速锯齿', 18: '横向震荡条', 19: '斜纹路肩带'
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
      { id: 6, label: '掉头' }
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
  11: '倒三角让行', 12: '矢量文字', 13: '菱形预告 ◇', 14: '单枚 > 箭头', 15: '徐行双三角'
};

function colorHex(id) {
  const c = COLORS.find(x => x.id === id);
  return c ? c.hex : '#E6E6E2';
}

function readTheme() {
  try { return window.localStorage.getItem('jm.theme') === 'vanilla' ? 'vanilla' : 'candy'; }
  catch { return 'candy'; }
}

function saveTheme(v) {
  try { window.localStorage.setItem('jm.theme', v); } catch {}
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
   JunctionMarkings — CS2-TrafficToolbox Design Language
   Dual Theme: Candy Lavender (default) + Obsidian Telemetry (.jm-theme-vanilla)
   All dimensions in rem for Cohtml / Gameface UI scaling.
   ===================================================================== */
.jm-root{position:fixed;inset:0;pointer-events:none;z-index:20}
.jm-shell{position:fixed;display:flex;flex-direction:column;width:544rem;max-width:calc(100vw - 24px);box-sizing:border-box;padding:12rem 12rem 12rem 10rem;background:#9a7fe6;color:#2e2550;border:1rem solid #8a6fd8;border-radius:16rem;font-family:var(--fontFamily);font-size:14rem;pointer-events:auto;box-shadow:0 8rem 26rem rgba(24,16,52,0.46)}
.jm-shell button{font-family:var(--fontFamily);cursor:pointer;box-sizing:border-box}
.jm-header{display:flex;align-items:center;justify-content:space-between;flex-shrink:0;margin-bottom:10rem;cursor:move}
.jm-brand{display:flex;align-items:center}
.jm-brand-icon{display:flex;align-items:center;justify-content:center;width:32rem;height:32rem;border-radius:8rem;background:#7f63d4;margin-right:9rem;flex-shrink:0}
.jm-brand-icon img{width:22rem;height:22rem}
.jm-brand-title{font-size:16rem;font-weight:700;color:#2e2550}
.jm-header-right{display:flex;align-items:center}
.jm-hdr-btn{display:flex;align-items:center;justify-content:center;width:26rem;height:26rem;margin-left:5rem;padding:0;border:0;border-radius:8rem;background:#efe9fb;color:#2e2550;font-size:15rem;font-weight:700;transition:background-color 140ms,transform 100ms}
.jm-hdr-btn:hover{background:#ffffff}
.jm-hdr-btn:active{transform:scale(.94)}
.jm-hdr-btn:disabled{opacity:.4;cursor:default}
.jm-hdr-btn[aria-pressed="true"]{background:#7a5fd6;color:#ffffff}
.jm-targetbar{display:flex;align-items:center;justify-content:space-between;margin:6rem 0 7rem;padding:6rem 10rem;border:1rem solid #ddd5f3;border-radius:10rem;background:#f6f2fd;font-size:12rem;color:#4b4170}
.jm-targetbar[data-live="1"]{border-color:#7a5fd6;background:#ece5fc;color:#4b33b0;font-weight:600}
.jm-targetbar button{padding:3rem 9rem;border:1rem solid #c9bdf0;border-radius:999rem;background:#ffffff;color:#4b33b0;font-size:11rem;font-weight:600;white-space:nowrap;margin-left:5rem}
.jm-targetbar button:hover{background:#ece5fc}
.jm-targetbar button[aria-pressed="true"]{background:#7a5fd6;border-color:#7a5fd6;color:#ffffff}
.jm-acc-children{margin:3rem 0 6rem 14rem;padding-left:8rem;border-left:2rem solid #d9cef5}
.jm-acc-child{display:flex;align-items:center;margin-top:4rem;padding:5rem 7rem 5rem 9rem;border:1rem solid #e7dff7;border-radius:9rem;background:#f8f5fe;cursor:pointer}
.jm-acc-child:hover{background:#efe8fb;border-color:#c9bdf0}
.jm-acc-child[data-sel="1"]{border-color:#7a5fd6;background:#ece5fc}
.jm-acc-chev{display:inline-flex;align-items:center;justify-content:center;width:18rem;height:18rem;margin-right:4rem;color:#7a5fd6;flex-shrink:0}

.jm-themeswitch{display:flex;margin-left:8rem;padding:3rem;border-radius:999rem;background:#7f63d4}
.jm-themeswitch button{display:flex;align-items:center;padding:4rem 10rem;border:0;border-radius:999rem;background:transparent;color:#ffffff!important;font-size:12rem}
.jm-themeswitch button[aria-pressed="true"]{background:#fdfcff;color:#2e2550!important;font-weight:600}
.jm-themeswitch i{width:11rem;height:11rem;margin-right:5rem;border-radius:50%;border:2rem solid #ffffff;display:block}
.jm-themeswitch i[data-k="candy"]{background:#9a7fe6}
.jm-themeswitch i[data-k="vanilla"]{background:#0d121a;border-color:#22d3ee}

.jm-body{display:flex;flex:1;min-height:0}
.jm-rail{position:relative;display:flex;flex-direction:column;width:46rem;flex-shrink:0}
.jm-rail-gap{flex:1;min-height:12rem}
.jm-module{position:relative;z-index:1;display:flex;align-items:center;justify-content:center;width:38rem;height:38rem;margin-top:4rem;padding:0;border:0;border-radius:10rem;background:transparent;color:#ffffff}
.jm-module.jm-first{margin-top:0}
.jm-module svg{opacity:.8;transition:transform 110ms ease-out,opacity 110ms ease-out}
.jm-module[aria-pressed="true"]{color:#7a5fd6}
.jm-module[aria-pressed="true"] svg{opacity:1}
.jm-module[aria-pressed="false"]:hover{background:rgba(255,255,255,.22)}
.jm-module:hover svg{transform:translateY(-2rem);opacity:1}
.jm-module:disabled{opacity:.38;cursor:default}
.jm-module:disabled:hover{background:transparent}
.jm-module:disabled:hover svg{transform:none}

.jm-tongue{position:absolute;left:0;right:0;height:38rem;background:#fdfcff;border-radius:10rem 0 0 10rem;pointer-events:none;transition:top 160ms ease}
.jm-tongue>i{position:absolute;right:0;width:12rem;height:12rem;background:#fdfcff}
.jm-tongue>i:first-child{top:-12rem}
.jm-tongue>i:last-child{bottom:-12rem}
.jm-tongue>i>b{display:block;width:100%;height:100%;background:#9a7fe6}
.jm-tongue>i:first-child>b{border-bottom-right-radius:12rem}
.jm-tongue>i:last-child>b{border-top-right-radius:12rem}
.jm-tongue[data-edge="top"]>i:first-child,.jm-tongue[data-edge="bottom"]>i:last-child{display:none}

.jm-main{flex:1;min-width:0;overflow-y:auto;padding:12rem 14rem;background:#fdfcff;border-radius:12rem}
.jm-heading{display:flex;align-items:center;justify-content:space-between;margin:0 0 8rem}
.jm-heading h2{margin:0;font-size:21rem;font-weight:700;line-height:1.15;color:#2e2550}
.jm-count{padding:2rem 10rem;border:1rem solid #c9bdf0;border-radius:999rem;background:#ece5fc;font-size:12rem;font-weight:600;color:#7a5fd6;white-space:nowrap}

.jm-hero{position:relative;display:flex;overflow:hidden;margin:8rem 0 9rem;border:1rem solid #e3dcf5;border-top-color:#c9bdf0;border-radius:12rem;background:#f6f2fd}
.jm-artbox{position:relative;width:42%;min-height:116rem;flex-shrink:0;background:#232b33;overflow:hidden}
.jm-artbox svg{position:absolute;left:0;top:0;width:100%;height:100%}
.jm-art-text{position:absolute;inset:0;display:flex;align-items:center;justify-content:center;font-size:24rem;font-weight:800;letter-spacing:2rem;pointer-events:none}
.jm-hero-text{flex:1;min-width:0;padding:10rem 13rem 38rem;display:flex;flex-direction:column}
.jm-hero-text.jm-nocta{padding-bottom:12rem}
.jm-hero-text strong{font-size:16rem;font-weight:700;color:#2e2550;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.jm-desc{display:block;margin-top:5rem;font-size:12rem;line-height:1.5;color:#6c6290}
.jm-hint{display:block;margin-top:4rem;font-size:12rem;color:#7a5fd6}
.jm-cta{position:absolute;right:10rem;bottom:9rem;padding:4rem 12rem;border:1rem solid #7a5fd6;border-radius:999rem;background:#ece5fc;font-size:12rem;font-weight:600;color:#7a5fd6}
.jm-cta:hover{background:#e2d8fa}

.jm-pills{display:flex;flex-wrap:wrap;margin:5rem -3rem 0}
.jm-pill{display:inline-flex;align-items:center;margin:2rem 3rem;padding:1rem 9rem;border:1rem solid #ddd5f3;border-radius:999rem;font-size:11rem;color:#2e2550;background:#fdfcff;white-space:nowrap}
.jm-pill[data-tone="mint"]{border-color:#c9bdf0;background:#ece5fc;color:#4b33b0;font-weight:600}
.jm-pill[data-tone="amber"]{border-color:#f0c77a;background:#fff3d6;color:#7a5208;font-weight:600}
.jm-pill[data-tone="rose"]{border-color:#f7a1a6;background:#f7a1a6;color:#6e1a24;font-weight:600}
.jm-pill[data-tone="green"]{border-color:#a8dfc0;background:#a8dfc0;color:#174f33;font-weight:600}
.jm-pill[data-tone="live"]{border-color:#bfe0f7;background:#bfe0f7;color:#174a72;font-weight:600}

.jm-tiles{display:flex;margin:8rem -3rem 8rem}
.jm-tile{flex:1;min-width:0;margin:0 3rem;padding:8rem 10rem;border:1rem solid #e3dcf5;border-top-color:#c9bdf0;border-radius:12rem;background:#f6f2fd}
.jm-tile small{display:block;font-size:11rem;color:#6c6290}
.jm-tile strong{display:block;font-size:17rem;font-weight:700;color:#2e2550;margin:1rem 0}
.jm-tile em{display:block;font-style:normal;font-size:10rem;color:#8a80ad;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}

.jm-bigaction{display:flex;align-items:center;justify-content:center;width:100%;margin:7rem 0 6rem;padding:9rem 12rem;border:0;border-radius:10rem;background:#7a5fd6;color:#ffffff;font-size:13rem;font-weight:600}
.jm-bigaction:hover{background:#8d73e3}
.jm-bigaction svg{margin-right:7rem}

.jm-cattabs{display:flex;margin:8rem -3rem 8rem}
.jm-cattabs button{flex:1;margin:0 3rem;padding:6rem 6rem;border:2rem solid transparent;border-radius:999rem;font-size:12rem;font-weight:600;text-align:center}
.jm-cattabs button[data-k="peach"]{background:#fddcc6;color:#7a3c12}
.jm-cattabs button[data-k="peach"][aria-selected="true"]{border-color:#e8925a}
.jm-cattabs button[data-k="lemon"]{background:#fdf0b8;color:#6e520a}
.jm-cattabs button[data-k="lemon"][aria-selected="true"]{border-color:#d9b52e}
.jm-cattabs button[data-k="lime"]{background:#e6f2c6;color:#46600f}
.jm-cattabs button[data-k="lime"][aria-selected="true"]{border-color:#93b83a}
.jm-cattabs button[data-k="mint"]{background:#cdeedb;color:#1d5f3e}
.jm-cattabs button[data-k="mint"][aria-selected="true"]{border-color:#4fae7c}

.jm-cardgrid{display:flex;flex-wrap:wrap;margin:4rem -3rem 8rem}
.jm-stylecard{display:flex;flex-direction:column;align-items:center;justify-content:center;width:31.5%;margin:3rem;padding:7rem 5rem;border:1.5rem solid #e3dcf5;border-radius:11rem;background:#f6f2fd;color:#2e2550;font-size:12rem;font-weight:500}
.jm-stylecard:hover{background:#efe8fb;border-color:#c9bdf0}
.jm-stylecard[aria-pressed="true"]{background:#ece5fc;border-color:#7a5fd6;color:#4b33b0;font-weight:700}
.jm-style-preview{width:100%;height:24rem;margin-bottom:5rem;border-radius:6rem;background:#2b333c;display:flex;align-items:center;justify-content:center;overflow:hidden}

.jm-swatchbar{display:flex;flex-direction:column;padding:7rem 11rem;border:1rem solid #e3dcf5;border-radius:12rem;background:#f6f2fd;margin-bottom:8rem}
.jm-swatchrow{display:flex;align-items:center;justify-content:space-between}
.jm-swatchrow + .jm-swatchrow{margin-top:6rem;padding-top:6rem;border-top:1rem solid rgba(122,95,214,0.16)}
.jm-swatchbar-label{font-size:12rem;font-weight:600;color:#4b4170;white-space:nowrap}
.jm-swatches{display:flex;align-items:center}
.jm-swatch{width:21rem;height:21rem;margin-left:7rem;padding:0;border-radius:50%;border:2rem solid rgba(46,37,80,0.25)}
.jm-swatch[aria-pressed="true"]{border-color:#7a5fd6;box-shadow:0 0 0 3rem rgba(122,95,214,0.34)}

.jm-caprow{display:flex;margin:6rem -4rem}
.jm-cap{flex:1;min-width:0;display:flex;align-items:center;margin:0 4rem;padding:6rem 10rem 6rem 6rem;border:1rem solid #ddd5f3;border-radius:999rem;background:#f6f2fd;text-align:left}
.jm-cap:hover{border-color:#c9bdf0}
.jm-cap[data-on="1"]{background:#ece5fc;border-color:#7a5fd6}
.jm-cap-ic{display:flex;align-items:center;justify-content:center;width:36rem;height:36rem;border-radius:50%;background:#fdfcff;color:#7a5fd6;flex-shrink:0}
.jm-cap-tx{flex:1;min-width:0;display:flex;flex-direction:column;margin:0 8rem}
.jm-cap-tx strong{font-size:13rem;color:#2e2550;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.jm-cap-tx small{font-size:11rem;color:#6c6290;margin-top:1rem;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.jm-cap[data-on="1"] .jm-cap-tx small{color:#7a5fd6}
.jm-track{display:flex;align-items:center;justify-content:flex-start;width:34rem;height:20rem;padding:3rem;border-radius:10rem;background:#c9bdf0;flex-shrink:0}
.jm-track[data-on="1"]{justify-content:flex-end;background:#7a5fd6}
.jm-track>span{width:14rem;height:14rem;border-radius:7rem;background:#ffffff}
.jm-track[data-on="1"]>span{background:#ece5fc}

.jm-slider-box{margin:7rem 0;padding:9rem 12rem;border:1rem solid #e3dcf5;border-radius:12rem;background:#f6f2fd}
.jm-slider-head{display:flex;justify-content:space-between;align-items:baseline;margin-bottom:7rem;font-size:12rem;color:#4b4170}
.jm-slider-head strong{font-size:14rem;color:#7a5fd6}
.jm-slider-head strong[data-home="1"]{color:#c98512}
.jm-slider-row{display:flex;align-items:center}
.jm-step-btn{display:flex;align-items:center;justify-content:center;width:24rem;height:24rem;padding:0;border:1rem solid #c9bdf0;border-radius:50%;background:#ffffff;color:#2e2550;font-size:15rem;flex-shrink:0}
.jm-step-btn:hover{border-color:#7a5fd6;color:#7a5fd6}
.jm-range-track{position:relative;flex:1;height:22rem;margin:0 10rem;cursor:pointer}
.jm-range-rail{position:absolute;left:0;right:0;top:8rem;height:6rem;border-radius:3rem;background:#e3dcf5}
.jm-range-fill{position:absolute;left:0;top:8rem;height:6rem;border-radius:3rem;background:#6b4fd0}
.jm-range-home{position:absolute;top:4rem;width:2rem;height:14rem;margin-left:-1rem;background:#d9a032}
.jm-range-knob{position:absolute;top:2rem;width:18rem;height:18rem;margin-left:-9rem;border-radius:50%;background:#7a5fd6;border:2rem solid #fdfcff}
.jm-slider-ticks{display:flex;justify-content:space-between;font-size:10rem;color:#8a80ad;margin-top:3rem;padding:0 34rem}

.jm-listhead{display:flex;align-items:center;justify-content:space-between;margin:11rem 0 4rem;font-size:12rem;font-weight:600;color:#6c6290}
.jm-listhead small{font-weight:400;font-size:11rem}
.jm-scope-btn{padding:2rem 9rem;border:1rem solid #c9bdf0;border-radius:999rem;background:#ece5fc;color:#4b33b0;font-size:11rem;font-weight:600;white-space:nowrap;cursor:pointer}
.jm-scope-btn:hover{background:#e2d8fa;border-color:#7a5fd6}
.jm-rulecard{display:flex;align-items:center;margin-top:5rem;padding:6rem 8rem 6rem 11rem;border:1rem solid #f6dbe3;border-radius:12rem;background:#fdeef2;cursor:pointer}
.jm-rulecard:hover{background:#fbe4eb;border-color:#e9b9c8}
.jm-rulecard[data-sel="1"]{border-color:#7a5fd6;background:#ece5fc}
.jm-rulecard-name{flex:1;min-width:0;font-size:13rem;font-weight:600;color:#2e2550;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;margin-right:6rem}
.jm-iconbtn{display:flex;align-items:center;justify-content:center;width:26rem;height:26rem;margin-left:4rem;padding:0;border:0;border-radius:999rem;background:transparent;color:#7a5fd6;flex-shrink:0}
.jm-iconbtn:hover{background:rgba(122,95,214,0.14)}

.jm-quick{display:flex;flex-wrap:wrap;margin:6rem -3rem}
.jm-quick button{margin:3rem;padding:5rem 12rem;border:1rem solid #ddd5f3;border-radius:999rem;background:#efe9fb;color:#2e2550;font-size:12rem;font-weight:500}
.jm-quick button:hover{background:#e5dbfa;border-color:#c9bdf0}
.jm-quick button[aria-pressed="true"]{background:#7a5fd6;border-color:#7a5fd6;color:#ffffff}
.jm-quick button.jm-danger{background:#fde4e9;border-color:#f0a0a8;color:#b4373f}
.jm-segbar{display:flex;gap:6rem;margin:6rem 0 8rem}
.jm-segbar button{flex:1;padding:6rem 10rem;border:1.5rem solid #d4caf2;border-radius:10rem;background:#efe9fb;color:#2e2550;font-size:12rem;font-weight:600;cursor:pointer;text-align:center}
.jm-segbar button:hover{background:#e5dbfa;border-color:#b8a5ea}
.jm-segbar button[aria-pressed="true"]{background:#7a5fd6;border-color:#7a5fd6;color:#ffffff;font-weight:700}
.jm-fold-body{margin:6rem 0 8rem;padding:8rem 10rem;border:1rem solid #dcd4f5;border-radius:10rem;background:#f7f4fe;color:#4b4170;font-size:12rem;line-height:1.55}
.jm-fold-body p{margin:2rem 0}

.jm-input{width:100%;box-sizing:border-box;padding:7rem 10rem;border:1.5rem solid #c9bdf0;border-radius:9rem;background:#ffffff;color:#2e2550;font-family:var(--fontFamily);font-size:13rem}
.jm-textarea{width:100%;height:86rem;box-sizing:border-box;padding:7rem 9rem;border:1.5rem solid #c9bdf0;border-radius:9rem;background:#ffffff;color:#2e2550;font-family:monospace;font-size:11rem}
.jm-pickhint{margin:7rem 0;padding:8rem 11rem;border:1rem dashed #c9bdf0;border-radius:10rem;font-size:12rem;line-height:1.5;color:#6c6290;background:rgba(236,229,252,0.35)}
.jm-toast{margin:6rem 0;padding:6rem 10rem;border:1rem solid #f0c77a;border-radius:9rem;background:#fff3d6;color:#7a5208;font-size:12rem}
.jm-empty{margin:8rem 0 4rem;font-size:12rem;color:#6c6290}

.jm-fold{display:flex;align-items:center;justify-content:space-between;width:100%;margin-top:11rem;padding:10rem 2rem 3rem;border:0;border-top:1rem solid #e3dcf5;background:transparent;color:#4b4170;font-size:13rem;font-weight:600;text-align:left}
.jm-reveal{padding:7rem 4rem 2rem;font-size:12rem;line-height:1.55;color:#6c6290}
.jm-reveal p{margin:0 0 4rem}

/* =====================================================================
   Obsidian Telemetry Dark Theme (.jm-theme-vanilla)
   ===================================================================== */
.jm-theme-vanilla .jm-shell{background:#080c12;border-color:#1e2b3c;color:#e6edf5;box-shadow:0 10rem 28rem rgba(0,0,0,0.68)}
.jm-theme-vanilla .jm-brand-icon{background:#131b26;border:1rem solid #1e2b3c}
.jm-theme-vanilla .jm-brand-title{color:#e6edf5}
.jm-theme-vanilla .jm-themeswitch{background:#090d14;border:1rem solid #1e2b3c}
.jm-theme-vanilla .jm-themeswitch button{color:#7d91a8!important}
.jm-theme-vanilla .jm-themeswitch button[aria-pressed="true"]{background:#0e2a38;color:#22d3ee!important}
.jm-theme-vanilla .jm-hdr-btn{background:#131b26;color:#b8c7d9;border:1rem solid #1e2b3c}
.jm-theme-vanilla .jm-hdr-btn:hover{background:#192434;color:#22d3ee;border-color:#2b3d54}
.jm-theme-vanilla .jm-hdr-btn[aria-pressed="true"]{background:#0e2a38;color:#22d3ee;border-color:#22d3ee}
.jm-theme-vanilla .jm-targetbar{background:#131b26;border-color:#1e2b3c;color:#8da2b8}
.jm-theme-vanilla .jm-targetbar[data-live="1"]{background:#0e2a38;border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-targetbar button{background:#16202e;border-color:#2b3d54;color:#e6edf5}
.jm-theme-vanilla .jm-targetbar button:hover{border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-targetbar button[aria-pressed="true"]{background:#22d3ee;border-color:#22d3ee;color:#06131c}
.jm-theme-vanilla .jm-acc-children{border-left-color:#1e3447}
.jm-theme-vanilla .jm-acc-child{background:#0f1620;border-color:#1e2b3c}
.jm-theme-vanilla .jm-acc-child:hover{background:#16202e;border-color:#2b3d54}
.jm-theme-vanilla .jm-acc-child[data-sel="1"]{background:#0e2a38;border-color:#22d3ee}
.jm-theme-vanilla .jm-acc-chev{color:#22d3ee}

.jm-theme-vanilla .jm-module{color:#7d91a8}
.jm-theme-vanilla .jm-module[aria-pressed="false"]:hover{background:rgba(34,211,238,0.12);color:#e6edf5}
.jm-theme-vanilla .jm-module[aria-pressed="true"]{color:#22d3ee}
.jm-theme-vanilla .jm-tongue{background:#0d121a;border-left:3rem solid #22d3ee;box-sizing:border-box}
.jm-theme-vanilla .jm-tongue>i{background:#0d121a}
.jm-theme-vanilla .jm-tongue>i>b{background:#080c12}

.jm-theme-vanilla .jm-main{background:#0d121a}
.jm-theme-vanilla .jm-heading h2{color:#e6edf5;border-left:3rem solid #22d3ee;padding-left:8rem}
.jm-theme-vanilla .jm-count{background:#0d2624;border-color:#1f5c52;color:#34d399}

.jm-theme-vanilla .jm-hero{background:#131b26;border-color:#1e2b3c;border-top-color:#2b3d54}
.jm-theme-vanilla .jm-hero-text strong{color:#e6edf5}
.jm-theme-vanilla .jm-desc{color:#8da2b8}
.jm-theme-vanilla .jm-hint{color:#22d3ee}
.jm-theme-vanilla .jm-cta{background:#0e2a38;border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-cta:hover{background:#13384a}

.jm-theme-vanilla .jm-pill{background:#16202e;border-color:#2b3d54;color:#b8c7d9}
.jm-theme-vanilla .jm-pill[data-tone="mint"]{background:#0e2a38;border-color:#1d5d73;color:#22d3ee}
.jm-theme-vanilla .jm-pill[data-tone="amber"]{background:#261d0e;border-color:#785316;color:#fbbf24}
.jm-theme-vanilla .jm-pill[data-tone="rose"]{background:#2d151d;border-color:#7f2334;color:#fb7185}
.jm-theme-vanilla .jm-pill[data-tone="green"]{background:#0e2922;border-color:#1f5c4e;color:#34d399}
.jm-theme-vanilla .jm-pill[data-tone="live"]{background:#0e2a38;border-color:#1d5d73;color:#38bdf8}

.jm-theme-vanilla .jm-tile{background:#131b26;border-color:#1e2b3c;border-top-color:#2b3d54}
.jm-theme-vanilla .jm-tile small{color:#7d91a8}
.jm-theme-vanilla .jm-tile strong{color:#e6edf5}
.jm-theme-vanilla .jm-tile em{color:#647891}

.jm-theme-vanilla .jm-bigaction{background:#0e2a38;border:1rem solid #22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-bigaction:hover{background:#13384a}

.jm-theme-vanilla .jm-cattabs{background:#090d14;padding:3rem;border:1rem solid #1e2b3c;border-radius:10rem;margin:8rem 0}
.jm-theme-vanilla .jm-cattabs button{border-radius:7rem;border-width:1.5rem;margin:0 2rem}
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
.jm-theme-vanilla .jm-swatch[aria-pressed="true"]{border-color:#22d3ee;box-shadow:0 0 0 3rem rgba(34,211,238,0.32)}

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

.jm-theme-vanilla .jm-slider-box{background:#131b26;border-color:#1e2b3c}
.jm-theme-vanilla .jm-slider-head{color:#b8c7d9}
.jm-theme-vanilla .jm-slider-head strong{color:#22d3ee}
.jm-theme-vanilla .jm-slider-head strong[data-home="1"]{color:#fbbf24}
.jm-theme-vanilla .jm-step-btn{background:#16202e;border-color:#2b3d54;color:#e6edf5}
.jm-theme-vanilla .jm-step-btn:hover{border-color:#22d3ee;color:#22d3ee}
.jm-theme-vanilla .jm-range-rail{background:#090d14}
.jm-theme-vanilla .jm-range-fill{background:#22d3ee}
.jm-theme-vanilla .jm-range-home{background:#f59e0b}
.jm-theme-vanilla .jm-range-knob{background:#22d3ee;border-color:#06131c}
.jm-theme-vanilla .jm-slider-ticks{color:#647891}

.jm-theme-vanilla .jm-listhead{color:#7d91a8}
.jm-theme-vanilla .jm-scope-btn{background:#0e2a38;border-color:#1d5d73;color:#22d3ee}
.jm-theme-vanilla .jm-scope-btn:hover{background:#13384a;border-color:#22d3ee}
.jm-theme-vanilla .jm-rulecard{background:#131b26;border-color:#1e2b3c;border-top-color:#2b3d54}
.jm-theme-vanilla .jm-rulecard:hover{background:#192434;border-color:#2b3d54}
.jm-theme-vanilla .jm-rulecard[data-sel="1"]{border-color:#22d3ee;background:#0e2a38}
.jm-theme-vanilla .jm-rulecard-name{color:#e6edf5}
.jm-theme-vanilla .jm-iconbtn{color:#22d3ee}
.jm-theme-vanilla .jm-iconbtn:hover{background:rgba(34,211,238,0.14)}

.jm-theme-vanilla .jm-quick button{background:#131b26;border-color:#2b3d54;color:#b8c7d9}
.jm-theme-vanilla .jm-quick button:hover{background:#192434;color:#22d3ee}
.jm-theme-vanilla .jm-quick button[aria-pressed="true"]{background:#22d3ee;border-color:#22d3ee;color:#06131c;font-weight:700}
.jm-theme-vanilla .jm-quick button.jm-danger{background:#2d151d;border-color:#7f2334;color:#fb7185}
.jm-theme-vanilla .jm-segbar button{background:#131b26;border-color:#2b3d54;color:#c9d7e8}
.jm-theme-vanilla .jm-segbar button:hover{background:#192434;border-color:#3b5678;color:#22d3ee}
.jm-theme-vanilla .jm-segbar button[aria-pressed="true"]{background:#22d3ee;border-color:#22d3ee;color:#06131c;font-weight:700}
.jm-theme-vanilla .jm-fold-body{background:#0f1722;border-color:#223247;color:#c5d4e6}

.jm-theme-vanilla .jm-input,.jm-theme-vanilla .jm-textarea{background:#090d14;border-color:#2b3d54;color:#e6edf5}
.jm-theme-vanilla .jm-pickhint{border-color:#2b3d54;color:#8da2b8;background:rgba(14,42,56,0.35)}
.jm-theme-vanilla .jm-toast{background:#261d0e;border-color:#785316;color:#fbbf24}
.jm-theme-vanilla .jm-empty{color:#7d91a8}
.jm-theme-vanilla .jm-fold{border-top-color:#1e2b3c;color:#b8c7d9}
.jm-theme-vanilla .jm-reveal{color:#7d91a8}
`;

// ---- Crisp inline SVG icons (Gameface-safe: pure paths/shapes, no SVG text or pattern) ----
const svgIcon = (size, ...children) =>
  h('svg', { 'aria-hidden': true, width: size, height: size, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 1.9, strokeLinecap: 'round', strokeLinejoin: 'round' }, ...children);

const TRASH_ICON = svgIcon(15, h('path', { d: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3' }));
const UNDO_ICON = svgIcon(15, h('path', { d: 'M9 7H4v5' }), h('path', { d: 'M4 12a8 8 0 1 1 2.4 5.7' }));
const REDO_ICON = svgIcon(15, h('path', { d: 'M15 7h5v5' }), h('path', { d: 'M20 12a8 8 0 1 0-2.4 5.7' }));
const EYE_ICON = svgIcon(15, h('path', { d: 'M2 12s3.8-6 10-6 10 6 10 6-3.8 6-10 6-10-6-10-6z' }), h('circle', { cx: 12, cy: 12, r: 2.8 }));
const EYE_OFF_ICON = svgIcon(15, h('path', { d: 'M3 3l18 18M10.6 10.6a2.6 2.6 0 0 0 3.4 3.4M6.5 6.8C4 8.5 2 12 2 12s3.8 6 10 6c1.9 0 3.6-.5 5-1.3M14.2 6.2C18.2 7.1 22 12 22 12s-1 1.6-2.7 3.1' }));

const RAIL_ICONS = {
  0: svgIcon(22, h('circle', { cx: 12, cy: 12, r: 5.5 }), h('path', { d: 'M12 2.5v4M12 17.5v4M2.5 12h4M17.5 12h4' }), h('circle', { cx: 12, cy: 12, r: 1.6, fill: 'currentColor' })),
  1: svgIcon(22, h('path', { d: 'M4 18C6 9 18 15 20 6' }), h('circle', { cx: 4, cy: 18, r: 2.2, fill: 'currentColor' }), h('circle', { cx: 20, cy: 6, r: 2.2, fill: 'currentColor' })),
  2: svgIcon(22, h('path', { d: 'M4 18Q12 4 20 18' }), h('path', { d: 'M7 10h10', strokeDasharray: '2 2' }), h('circle', { cx: 12, cy: 10, r: 2.1, fill: 'currentColor' }), h('circle', { cx: 5.5, cy: 10, r: 1.4 }), h('circle', { cx: 18.5, cy: 10, r: 1.4 })),
  3: svgIcon(22, h('path', { d: 'M3 17L12 12' }), h('path', { d: 'M12 12L21 7', strokeDasharray: '2.5 2.5' }), h('path', { d: 'M7 4L17 20', opacity: 0.55 }), h('circle', { cx: 12, cy: 12, r: 2.5, fill: 'currentColor' })),
  4: svgIcon(22, h('path', { d: 'M12 3.5L20 19.5Q12 17 4 19.5Z' }), h('path', { d: 'M9.5 11.5L14.5 9M7.8 15.5L16.5 12.2M6.8 18.2L18 15.2', strokeWidth: 1.5 })),
  5: svgIcon(22, h('path', { d: 'M12 20V5M7.5 9.5L12 5l4.5 4.5' }), h('path', { d: 'M12 14Q12 10 17.5 10M15 7.5L17.5 10L15 12.5' })),
  storage: svgIcon(22, h('path', { d: 'M5 4h11l3 3v13H5z' }), h('path', { d: 'M8 4v5h7V4M8 20v-6h8v6' }))
};

function linePreviewSvg(kind, hex) {
  const mk = (...ch) => h('svg', { 'aria-hidden': true, width: 64, height: 20, viewBox: '0 0 64 20', fill: 'none' }, ...ch);
  if (kind === 1) return mk(h('line', { x1: 4, y1: 10, x2: 60, y2: 10, stroke: hex, strokeWidth: 3.2 }));
  if (kind === 2) return mk(h('line', { x1: 4, y1: 10, x2: 60, y2: 10, stroke: hex, strokeWidth: 3, strokeDasharray: '10 7' }));
  if (kind === 3) return mk(h('line', { x1: 4, y1: 7, x2: 60, y2: 7, stroke: hex, strokeWidth: 2.2 }), h('line', { x1: 4, y1: 13, x2: 60, y2: 13, stroke: hex, strokeWidth: 2.2 }));
  if (kind === 5) return mk(h('line', { x1: 4, y1: 7, x2: 60, y2: 7, stroke: hex, strokeWidth: 2.2 }), h('line', { x1: 4, y1: 13, x2: 60, y2: 13, stroke: hex, strokeWidth: 2.2, strokeDasharray: '8 6' }));
  if (kind === 7) return mk(h('line', { x1: 4, y1: 10, x2: 60, y2: 10, stroke: hex, strokeWidth: 5, strokeDasharray: '8 6' }));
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
  if (kind === 16) return mk(
    h('path', { d: 'M5 7h8v6H5zM19 7h8v6h-8zM33 7h8v6h-8zM47 7h8v6h-8z', fill: hex })
  );
  if (kind === 17) return mk(
    h('path', { d: 'M6 4h5l-1 4H7zM18 4h5l-1 4h-3zM30 4h5l-1 4h-3zM42 4h5l-1 4h-3zM54 4h5l-1 4h-3z', fill: hex }),
    h('path', { d: 'M6 16h5l-1-4H7zM18 16h5l-1-4h-3zM30 16h5l-1-4h-3zM42 16h5l-1-4h-3zM54 16h5l-1-4h-3z', fill: hex })
  );
  if (kind === 18) return mk(
    h('path', { d: 'M8 4v12M18 4v12M28 4v12M38 4v12M48 4v12M58 4v12', stroke: hex, strokeWidth: 2.8 })
  );
  if (kind === 19) return mk(
    h('line', { x1: 3, y1: 4, x2: 61, y2: 4, stroke: hex, strokeWidth: 1.8 }),
    h('line', { x1: 3, y1: 16, x2: 61, y2: 16, stroke: hex, strokeWidth: 1.8 }),
    h('path', { d: 'M7 16L14 4M17 16L24 4M27 16L34 4M37 16L44 4M47 16L54 4', stroke: hex, strokeWidth: 2.4 })
  );
  return mk(
    h('line', { x1: 12, y1: 10, x2: 52, y2: 10, stroke: '#7d91a8', strokeWidth: 2, strokeDasharray: '3 3' }),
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
  return [];
}

function symPreviewSvg(kind, hex) {
  if (kind === 12) return h('span', { style: { color: hex, fontSize: '12rem', fontWeight: 800, letterSpacing: '1rem' } }, 'Tt');
  return h('svg', { 'aria-hidden': true, width: 28, height: 22, viewBox: '0 0 28 24', fill: 'none' }, ...symPaths(kind, hex));
}

// Compute mathematically clipped hatch lines inside a triangle [(90,14), (146,108), (34,108)] — 100% Cohtml-safe!
function goreHatchLines(angleDeg, spacingM, widthM, hex, kind) {
  const poly = [[90, 14], [146, 108], [34, 108]];
  const lines = [];
  const step = Math.max(5.5, Math.min(20, spacingM * 10));
  const sw = Math.max(1.1, Math.min(step * 0.72, (widthM || 0.15) * 9.5));
  const addSet = (deg, w) => {
    const rad = (deg * Math.PI) / 180;
    const dx = Math.cos(rad), dy = Math.sin(rad);
    const nx = -dy, ny = dx;
    let minP = Infinity, maxP = -Infinity;
    for (const [px, py] of poly) {
      const proj = px * nx + py * ny;
      if (proj < minP) minP = proj;
      if (proj > maxP) maxP = proj;
    }
    for (let p = minP + step * 0.5; p < maxP; p += step) {
      const hits = [];
      for (let i = 0; i < 3; i++) {
        const [x1, y1] = poly[i], [x2, y2] = poly[(i + 1) % 3];
        const d1 = x1 * nx + y1 * ny - p;
        const d2 = x2 * nx + y2 * ny - p;
        if ((d1 <= 0 && d2 > 0) || (d2 <= 0 && d1 > 0)) {
          const t = d1 / (d1 - d2);
          hits.push([x1 + (x2 - x1) * t, y1 + (y2 - y1) * t]);
        }
      }
      if (hits.length >= 2) {
        lines.push(h('line', {
          key: deg + '-' + lines.length,
          x1: hits[0][0].toFixed(1), y1: hits[0][1].toFixed(1),
          x2: hits[1][0].toFixed(1), y2: hits[1][1].toFixed(1),
          stroke: hex, strokeWidth: w.toFixed(1)
        }));
      }
    }
  };
  if (kind === 1) addSet(angleDeg, sw);
  else if (kind === 2) { addSet(angleDeg, sw); addSet(180 - angleDeg, sw); }
  else if (kind === 3) { addSet(angleDeg, sw); addSet(angleDeg + 90, sw); }
  return lines;
}

function HeroArt({ tab, st, ls, fb, sb }) {
  const wrap = (...ch) => h('svg', { 'aria-hidden': true, viewBox: '0 0 180 120', preserveAspectRatio: 'xMidYMid slice' },
    h('rect', { width: 180, height: 120, fill: '#232b33' }), ...ch);

  if (tab === 0) {
    if (st.IsRoadSegment) {
      return wrap(
        h('rect', { x: 0, y: 12, width: 180, height: 96, fill: '#3a4048' }),
        h('line', { x1: 0, y1: 15, x2: 180, y2: 15, stroke: '#E6E6E2', strokeWidth: 2 }),
        h('line', { x1: 0, y1: 105, x2: 180, y2: 105, stroke: '#E6E6E2', strokeWidth: 2 }),
        // Top lane: Wangan blue Shuto blocks
        h('line', { x1: 0, y1: 21, x2: 180, y2: 21, stroke: '#38A5E0', strokeWidth: 5, strokeDasharray: '10 9' }),
        h('line', { x1: 0, y1: 39, x2: 180, y2: 39, stroke: '#38A5E0', strokeWidth: 5, strokeDasharray: '10 9' }),
        // Middle lane: Terracotta chevron lane
        h('rect', { x: 0, y: 47, width: 180, height: 26, fill: '#C86438' }),
        h('line', { x1: 0, y1: 48, x2: 180, y2: 48, stroke: '#E6E6E2', strokeWidth: 1.8 }),
        h('line', { x1: 0, y1: 72, x2: 180, y2: 72, stroke: '#E6E6E2', strokeWidth: 1.8 }),
        h('path', { d: 'M26 53L36 60L26 67M72 53L82 60L72 67M118 53L128 60L118 67M158 53L168 60L158 67', fill: 'none', stroke: '#E6E6E2', strokeWidth: 2.6, strokeLinecap: 'round', strokeLinejoin: 'round' }),
        // Bottom lane: Coral Shuto blocks
        h('line', { x1: 0, y1: 81, x2: 180, y2: 81, stroke: '#DF5E68', strokeWidth: 5, strokeDasharray: '10 9' }),
        h('line', { x1: 0, y1: 99, x2: 180, y2: 99, stroke: '#DF5E68', strokeWidth: 5, strokeDasharray: '10 9' })
      );
    }
    if (st.IsVanillaRoundabout || st.IsMultiNodeCluster) {
      return wrap(
        h('path', { d: 'M90 0V120M0 60H180', stroke: '#3a4048', strokeWidth: 30 }),
        h('circle', { cx: 90, cy: 60, r: 44, fill: '#3a4048' }),
        h('circle', { cx: 90, cy: 60, r: 40, fill: 'none', stroke: '#B84237', strokeWidth: 4.5, opacity: 0.9 }),
        h('circle', { cx: 90, cy: 60, r: 29, fill: 'none', stroke: '#E6E6E2', strokeWidth: 1.6, strokeDasharray: '7 5' }),
        h('circle', { cx: 90, cy: 60, r: 18, fill: '#2e5235', stroke: '#cfd5dc', strokeWidth: 1.6 }),
        h('path', { d: 'M77 16h26M77 104h26M33 48v24M147 48v24', stroke: '#E6E6E2', strokeWidth: 3.4, strokeDasharray: '3 3' })
      );
    }
    return wrap(
      h('path', { d: 'M90 0V120M0 60H180', stroke: '#3a4048', strokeWidth: 46 }),
      h('path', { d: 'M68 38Q90 54 112 38M68 82Q90 66 112 82', fill: 'none', stroke: '#E6E6E2', strokeWidth: 1.8, strokeDasharray: '6 5' }),
      h('path', { d: 'M72 30h36M72 90h36M56 44v32M124 44v32', stroke: '#E6E6E2', strokeWidth: 4.2, strokeDasharray: '3.5 3.5' }),
      h('circle', { cx: 90, cy: 60, r: 4, fill: '#22d3ee' })
    );
  }

  if (tab === 3 && st.TrimEraseMode !== false) {
    return wrap(
      h('path', { d: 'M12 86Q90 42 168 62', fill: 'none', stroke: '#F0B814', strokeWidth: 3.5 }),
      h('path', { d: 'M32 104Q86 68 96 58', fill: 'none', stroke: '#E6E6E2', strokeWidth: 3.5 }),
      h('path', { d: 'M96 58Q118 36 154 20', fill: 'none', stroke: '#fb4b55', strokeWidth: 4.0, strokeDasharray: '7 5' }),
      h('circle', { cx: 96, cy: 58, r: 6.5, fill: 'none', stroke: '#fde047', strokeWidth: 2.2 }),
      h('circle', { cx: 154, cy: 20, r: 5.5, fill: 'none', stroke: '#fde047', strokeWidth: 2.0 }),
      h('path', { d: 'M118 32L134 48M134 32L118 48', fill: 'none', stroke: '#fb4b55', strokeWidth: 2.6, strokeLinecap: 'round' })
    );
  }

  if (tab === 1 || tab === 3) {
    const hex = colorHex(ls.Color);
    const k = ls.Kind;
    const strokeParts = [];
    if (k === 1) strokeParts.push(h('path', { key: 'a', d: 'M12 84Q90 34 168 60', fill: 'none', stroke: hex, strokeWidth: 4 }));
    else if (k === 2) strokeParts.push(h('path', { key: 'a', d: 'M12 84Q90 34 168 60', fill: 'none', stroke: hex, strokeWidth: 3.6, strokeDasharray: '14 10' }));
    else if (k === 3) strokeParts.push(h('path', { key: 'a', d: 'M12 80Q90 30 168 56', fill: 'none', stroke: hex, strokeWidth: 2.5 }), h('path', { key: 'b', d: 'M12 88Q90 38 168 64', fill: 'none', stroke: hex, strokeWidth: 2.5 }));
    else if (k === 5) strokeParts.push(h('path', { key: 'a', d: 'M12 80Q90 30 168 56', fill: 'none', stroke: hex, strokeWidth: 2.5 }), h('path', { key: 'b', d: 'M12 88Q90 38 168 64', fill: 'none', stroke: hex, strokeWidth: 2.5, strokeDasharray: '10 8' }));
    else if (k === 7) strokeParts.push(h('path', { key: 'a', d: 'M12 84Q90 34 168 60', fill: 'none', stroke: hex, strokeWidth: 6.5, strokeDasharray: '10 8' }));
    else if (k === 8) strokeParts.push(h('path', { key: 'a', d: 'M24 75L32 61L40 72ZM52 62L60 48L68 59ZM80 54L88 41L96 54ZM110 54L118 42L126 57ZM140 58L148 47L156 62Z', fill: hex }));
    else if (k === 9) strokeParts.push(h('path', { key: 'a', d: 'M18 78Q90 34 162 60', fill: 'none', stroke: hex, strokeWidth: 18, strokeDasharray: '6 6' }));
    else if (k === 10) strokeParts.push(
      h('path', { key: 'a', d: 'M12 84Q90 34 168 60', fill: 'none', stroke: '#B84237', strokeWidth: 20 }),
      h('path', { key: 'b', d: 'M12 75Q90 25 168 51', fill: 'none', stroke: '#E6E6E2', strokeWidth: 3, strokeDasharray: '7 7' }),
      h('path', { key: 'c', d: 'M12 93Q90 43 168 69', fill: 'none', stroke: '#E6E6E2', strokeWidth: 3, strokeDasharray: '7 7' })
    );
    else if (k === 11) strokeParts.push(h('path', { key: 'a', d: 'M16 84Q90 34 164 60', fill: 'none', stroke: hex, strokeWidth: 8.5 }));
    else if (k === 12) strokeParts.push(
      h('path', { key: 'a', d: 'M14 84Q90 34 166 60', fill: 'none', stroke: '#858e98', strokeWidth: 13, strokeLinecap: 'round' }),
      h('path', { key: 'b', d: 'M14 82Q90 32 166 58', fill: 'none', stroke: '#e2e6eb', strokeWidth: 8, strokeLinecap: 'round' })
    );
    else if (k === 13) strokeParts.push(
      h('path', { key: 'a', d: 'M12 72Q90 22 168 48', fill: 'none', stroke: hex, strokeWidth: 6, strokeDasharray: '10 9' }),
      h('path', { key: 'b', d: 'M12 96Q90 46 168 72', fill: 'none', stroke: hex, strokeWidth: 6, strokeDasharray: '10 9' })
    );
    else if (k === 14) strokeParts.push(
      h('path', { key: 'a', d: 'M12 84Q90 34 168 60', fill: 'none', stroke: hex, strokeWidth: 28 }),
      h('path', { key: 'b', d: 'M12 71Q90 21 168 47', fill: 'none', stroke: '#E6E6E2', strokeWidth: 2.2 }),
      h('path', { key: 'c', d: 'M12 97Q90 47 168 73', fill: 'none', stroke: '#E6E6E2', strokeWidth: 2.2 }),
      h('path', { key: 'd', d: 'M36 64L46 66L38 74M84 52L94 56L86 64M132 52L142 58L132 64', fill: 'none', stroke: '#E6E6E2', strokeWidth: 2.6, strokeLinecap: 'round', strokeLinejoin: 'round' })
    );
    else if (k === 15) strokeParts.push(
      h('path', { key: 'a', d: 'M12 84Q90 34 168 60', fill: 'none', stroke: hex, strokeWidth: 28 }),
      ls.FlipSide && h('path', { key: 'b', d: 'M12 71Q90 21 168 47', fill: 'none', stroke: '#E6E6E2', strokeWidth: 2.2 }),
      ls.FlipSide && h('path', { key: 'c', d: 'M12 97Q90 47 168 73', fill: 'none', stroke: '#E6E6E2', strokeWidth: 2.2 })
    );
    else if (k === 16) strokeParts.push(
      h('path', { key: 'a', d: 'M12 84Q90 34 168 60', fill: 'none', stroke: hex, strokeWidth: 8, strokeDasharray: '10 9' })
    );
    else if (k === 17) strokeParts.push(
      h('path', { key: 'a', d: 'M12 72Q90 22 168 48', fill: 'none', stroke: hex, strokeWidth: 5.5, strokeDasharray: '5 8' }),
      h('path', { key: 'b', d: 'M12 96Q90 46 168 72', fill: 'none', stroke: hex, strokeWidth: 5.5, strokeDasharray: '5 8' })
    );
    else if (k === 18) strokeParts.push(
      h('path', { key: 'a', d: 'M14 84Q90 34 166 60', fill: 'none', stroke: hex, strokeWidth: 24, strokeDasharray: '4 10' })
    );
    else if (k === 19) strokeParts.push(
      h('path', { key: 'a', d: 'M12 73Q90 23 168 49', fill: 'none', stroke: hex, strokeWidth: 2.4 }),
      h('path', { key: 'b', d: 'M12 95Q90 45 168 71', fill: 'none', stroke: hex, strokeWidth: 2.4 }),
      h('path', { key: 'c', d: 'M24 89L38 64M46 77L60 52M70 67L84 44M96 63L110 42M122 64L136 45M146 68L160 51', fill: 'none', stroke: hex, strokeWidth: 3.2 })
    );
    else strokeParts.push(h('path', { key: 'a', d: 'M12 84Q90 34 168 60', fill: 'none', stroke: '#fb7185', strokeWidth: 2.5, strokeDasharray: '5 5' }));

    return wrap(
      h('rect', { x: 0, y: 14, width: 180, height: 92, fill: '#3a4048' }),
      ...strokeParts,
      tab === 3
        ? h('g', null,
            h('path', { d: 'M55 10Q88 62 118 114', fill: 'none', stroke: '#9aa8b6', strokeWidth: 2.2, strokeDasharray: '6 5', opacity: 0.7 }),
            h('circle', { cx: 86, cy: 55, r: 5, fill: '#22d3ee', stroke: '#080c12', strokeWidth: 1.6 }))
        : h('g', null,
            h('circle', { cx: 16, cy: 82, r: 4.5, fill: '#22d3ee' }),
            h('circle', { cx: 164, cy: 59, r: 4.5, fill: '#22d3ee' }))
    );
  }

  if (tab === 2) {
    return wrap(
      h('rect', { x: 0, y: 14, width: 180, height: 92, fill: '#3a4048' }),
      h('path', { d: 'M18 94C46 22 134 22 162 94', fill: 'none', stroke: '#E6E6E2', strokeWidth: 3.2 }),
      h('line', { x1: 18, y1: 94, x2: 54, y2: 28, stroke: '#38bdf8', strokeWidth: 1.5, strokeDasharray: '3 3' }),
      h('line', { x1: 162, y1: 94, x2: 126, y2: 28, stroke: '#38bdf8', strokeWidth: 1.5, strokeDasharray: '3 3' }),
      h('circle', { cx: 54, cy: 28, r: 5, fill: '#38bdf8', stroke: '#ffffff', strokeWidth: 1.5 }),
      h('circle', { cx: 126, cy: 28, r: 5, fill: '#38bdf8', stroke: '#ffffff', strokeWidth: 1.5 }),
      h('circle', { cx: 18, cy: 94, r: 4, fill: '#a78bfa' }),
      h('circle', { cx: 162, cy: 94, r: 4, fill: '#a78bfa' })
    );
  }

  if (tab === 4) {
    const hex = colorHex(fb.Color);
    const solidFill = fb.Kind === 0 ? hex : 'none';
    const hatchLines = fb.Kind === 0 ? [] : goreHatchLines(fb.AngleDeg || 45, fb.StripeSpacing || 0.95, fb.StripeWidth || 0.40, hex, fb.Kind);
    return wrap(
      h('path', { d: 'M0 120L60 0L122 0L180 120Z', fill: '#3a4048' }),
      h('polygon', { points: '90,14 146,108 34,108', fill: solidFill }),
      ...hatchLines,
      fb.DrawBorder && h('polygon', { points: '90,14 146,108 34,108', fill: 'none', stroke: hex, strokeWidth: Math.max(1.2, (fb.BorderWidth || 0.16) * 11).toFixed(1), strokeLinejoin: 'round' })
    );
  }

  if (tab === 5) {
    const hex = colorHex(sb.Color);
    return h(React.Fragment, null,
      wrap(
        h('rect', { x: 26, y: 0, width: 128, height: 120, fill: '#3a4048' }),
        h('line', { x1: 30, y1: 0, x2: 30, y2: 120, stroke: '#E6E6E2', strokeWidth: 2, opacity: 0.65 }),
        h('line', { x1: 150, y1: 0, x2: 150, y2: 120, stroke: '#E6E6E2', strokeWidth: 2, opacity: 0.65 }),
        sb.Kind !== 12 && h('g', { transform: 'translate(54 24) scale(2.6)' }, ...symPaths(sb.Kind, hex))
      ),
      sb.Kind === 12 && h('div', { className: 'jm-art-text', style: { color: hex } }, (sb.Text || 'BUS').slice(0, 5))
    );
  }

  // Storage hero
  return wrap(
    h('rect', { x: 26, y: 20, width: 128, height: 80, rx: 10, fill: '#18222e', stroke: '#34d399', strokeWidth: 1.8 }),
    h('path', { d: 'M46 46h88M46 60h64M46 74h76', stroke: '#34d399', strokeWidth: 3, strokeLinecap: 'round', opacity: 0.85 })
  );
}

// Mouse-draggable stepper slider (CS2-TrafficToolbox SpeedSlider architecture, Gameface-safe)
function StepperSlider({ label, value, min, max, step, homeValue, format, leftTick, midTick, rightTick, onChange }) {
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
      if (typeof m.buttons === 'number' && (m.buttons & 1) === 0) {
        finish();
        return;
      }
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
  return h('div', { className: 'jm-slider-box' },
    h('div', { className: 'jm-slider-head' },
      h('span', null, label),
      h('strong', { 'data-home': isHome ? '1' : '0' }, format(cur) + (isHome ? ' · 默认' : ''))
    ),
    h('div', { className: 'jm-slider-row' },
      h('button', { type: 'button', className: 'jm-step-btn', onClick: () => onChange(+clamp(value - step).toFixed(3)) }, '−'),
      h('div', { ref: trackRef, className: 'jm-range-track', onMouseDown: onDown },
        h('span', { className: 'jm-range-rail' }),
        h('span', { className: 'jm-range-fill', style: { width: pos(cur) + '%' } }),
        homeValue != null && h('span', { className: 'jm-range-home', style: { left: pos(homeValue) + '%' } }),
        h('span', { className: 'jm-range-knob', style: { left: pos(cur) + '%' } })
      ),
      h('button', { type: 'button', className: 'jm-step-btn', onClick: () => onChange(+clamp(value + step).toFixed(3)) }, '+')
    ),
    h('div', { className: 'jm-slider-ticks' },
      h('span', null, leftTick),
      h('span', null, midTick || ''),
      h('span', null, rightTick)
    )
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

function StudioPanel() {
  readStrings();
  const raw = useValue(state$) || '{}';
  const [theme, setTheme] = useState(readTheme);
  const [storageOpen, setStorageOpen] = useState(false);
  const [lineCat, setLineCat] = useState('basic');
  const [symCat, setSymCat] = useState('std');
  const [foldOpen, setFoldOpen] = useState(false);
  const [expandedKeys, setExpandedKeys] = useState({});
  const [showAllRegions, setShowAllRegions] = useState(false);
  const [renameKey, setRenameKey] = useState('');
  const [renameDraft, setRenameDraft] = useState('');
  const [importText, setImportText] = useState('');
  const [position, setPosition] = useState(null);
  const [dock, setDock] = useState(() => ({ top: 68, bottom: (window.innerHeight || 1080) - 118 }));
  const panelRef = useRef(null);
  const mainRef = useRef(null);
  const listHeadRef = useRef(null);
  const dragRef = useRef(null);

  let st = {};
  try { st = JSON.parse(raw); } catch {}
  const active = !!st.Active;

  useEffect(() => {
    if (!active) {
      setPosition(null);
      setStorageOpen(false);
      setShowAllRegions(false);
      setExpandedKeys({});
      setRenameKey('');
      setRenameDraft('');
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

  const activeKey = st.JunctionKey || '';
  useEffect(() => {
    setExpandedKeys({});
  }, [activeKey]);

  useEffect(() => {
    const endDrag = () => { dragRef.current = null; };
    const move = e => {
      if (!dragRef.current) return;
      const r = panelRef.current?.getBoundingClientRect();
      setPosition(clampPosition(e.clientX - dragRef.current.x, e.clientY - dragRef.current.y, r?.width || 544, Math.max(r?.height || 400, 220), window.innerWidth, window.innerHeight));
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

  if (!active) return null;

  const ls = st.LineStyle || { Kind: 1, Color: 0, Width: 0.16, DashLength: 2, GapLength: 2, DoubleGap: 0.20, CrosswalkLength: 3, SharkBase: 0.5, SharkHeight: 0.65, SharkGap: 0.25, FlipSide: false, Layer: 1 };
  const fb = st.FillerBrush || { Kind: 1, Color: 0, BorderColor: 0, DrawBorder: true, BorderWidth: 0.18, StripeWidth: 0.4, StripeSpacing: 0.95, AngleDeg: 45 };
  const sb = st.SymbolBrush || { Kind: 0, Color: 0, Text: 'BUS', Width: 1.6, Length: 3.5 };

  const patchLine = patch => trigger('JunctionMarkings', 'setLineStyle', JSON.stringify({ ...ls, ...patch }));
  const patchFill = patch => trigger('JunctionMarkings', 'setFillerBrush', JSON.stringify({ ...fb, ...patch }));
  const patchSym = patch => trigger('JunctionMarkings', 'setSymbolBrush', JSON.stringify({ ...sb, ...patch }));

  const stop = e => e.stopPropagation();
  const pickTheme = k => e => { stop(e); setTheme(k); saveTheme(k); };
  const startDrag = e => {
    if (e.button !== 0) return;
    const rect = panelRef.current?.getBoundingClientRect() || { left: position?.x || 12, top: position?.y || dock.top };
    dragRef.current = { x: e.clientX - rect.left, y: e.clientY - rect.top };
    e.preventDefault();
    stop(e);
  };

  const tab = storageOpen ? 'storage' : (st.Mode || 0);
  const topRail = [
    { id: 0, label: '路口总览' },
    { id: 1, label: '曲线连线' },
    { id: 2, label: '曲率手柄' },
    { id: 3, label: '剪切分段 (X)' },
    { id: 4, label: '闭合填充' },
    { id: 5, label: '箭头文字' }
  ];

  const selectRail = id => {
    if (id === 'storage') {
      setStorageOpen(true);
      trigger('JunctionMarkings', 'exportJson');
      return;
    }
    setStorageOpen(false);
    trigger('JunctionMarkings', 'setMode', id);
  };

  const isFirst = !storageOpen && tab === 0;
  const isLast = storageOpen;
  const tongueStyle = isLast
    ? { bottom: '0rem', top: 'auto', height: '38rem' }
    : { top: (tab * 42) + 'rem', height: isFirst ? '40rem' : '38rem' };

  const junctionLabel = !st.HasJunction
    ? '选择路口、环岛或路段'
    : (st.DisplayName && st.DisplayName.length > 0)
      ? st.DisplayName
      : st.IsRoadSegment
        ? `路段 / 高架桥 (${st.EdgeCount || 1} 段)`
        : st.IsVanillaRoundabout
          ? '原版环岛'
          : st.IsMultiNodeCluster
            ? `多节点环岛 (${st.NodeCount} 节点)`
            : '标准路口';

  const EDIT_ICON = svgIcon(13, h('path', { d: 'M12 20h9M16.5 3.5a2.1 2.1 0 013 3L7 19l-4 1 1-4 12.5-12.5z' }));
  const startRename = (key, curName) => { setRenameKey(key); setRenameDraft(curName || ''); };
  const commitRename = (key, name) => {
    trigger('JunctionMarkings', 'renameJunction', JSON.stringify({ Key: key, Name: (name || '').trim() }));
    setRenameKey('');
    setRenameDraft('');
  };
  const renderRenameBox = (key, autoName) => h('div', {
    key: 'rbox-' + key,
    style: { display: 'flex', alignItems: 'center', gap: '5rem', margin: '4rem 0 6rem', padding: '5rem 7rem', borderRadius: '8rem', background: 'rgba(56,189,248,0.08)', border: '1rem solid rgba(56,189,248,0.28)' },
    onClick: stop
  },
    h('input', {
      className: 'jm-input',
      style: { flex: 1, padding: '4rem 7rem', fontSize: '12rem' },
      value: renameDraft,
      placeholder: autoName ? `留空恢复路名：${autoName}` : '输入自定义名称（如：沙江大道×通学路）',
      onKeyDown: e => {
        stop(e);
        if (e.key === 'Enter') commitRename(key, renameDraft);
        else if (e.key === 'Escape') { setRenameKey(''); setRenameDraft(''); }
      },
      onChange: e => setRenameDraft(e.target.value)
    }),
    h('button', {
      type: 'button', className: 'jm-iconbtn', title: '保存名称',
      style: { padding: '4rem 7rem', fontSize: '11rem', width: 'auto' },
      onClick: () => commitRename(key, renameDraft)
    }, '保存'),
    h('button', {
      type: 'button', className: 'jm-iconbtn', title: '恢复自动读取的道路名称',
      style: { padding: '4rem 6rem', fontSize: '11rem', width: 'auto' },
      onClick: () => commitRename(key, '')
    }, '还原'),
    h('button', {
      type: 'button', className: 'jm-iconbtn', title: '取消',
      style: { padding: '4rem 6rem', fontSize: '11rem', width: 'auto' },
      onClick: () => { setRenameKey(''); setRenameDraft(''); }
    }, '×')
  );

  const curves = st.Curves || [];
  const fillers = st.Fillers || [];
  const symbols = st.Symbols || [];
  const junctions = st.Junctions || [];

  const isGroupExpanded = key => (key in expandedKeys) ? !!expandedKeys[key] : (key === st.JunctionKey);
  const toggleGroupExpand = key => setExpandedKeys(prev => ({ ...prev, [key]: !isGroupExpanded(key) }));

  const renderRegionChildRows = (jKey, curveItems, fillerItems, symbolItems, isCurrent) => {
    const cList = curveItems || [];
    const fList = fillerItems || [];
    const sList = symbolItems || [];
    if (cList.length === 0 && fList.length === 0 && sList.length === 0)
      return h('p', { key: 'emp', className: 'jm-empty', style: { margin: '4rem 0' } }, '当前区域暂无标线或填充，点击锚点开始绘制或按 Alt+左键点选路面标线。');
    return [
      ...cList.map((c, cIdx) => {
        const isSel = isCurrent && c.Id === st.SelectedCurveId;
        const segN = c.SegmentCount || 1;
        const label = segN > 1
          ? `连续涂装 #${cIdx + 1} (${segN}段)`
          : `${c.IsBoundary ? '路缘边界' : c.Kind === 12 ? '3D 矮路缘' : c.Kind >= 13 ? '车道涂装' : '标线'} #${cIdx + 1}`;
        return h('div', {
          key: 'c-' + c.Id, className: 'jm-acc-child',
          'data-sel': isSel ? '1' : '0',
          onClick: () => trigger('JunctionMarkings', 'selectJunctionCurve', JSON.stringify({ Key: jKey, CurveId: c.Id }))
        },
          h('span', { className: 'jm-rulecard-name' }, label),
          h('span', { className: 'jm-pill', 'data-tone': c.Kind === 12 ? 'amber' : c.Kind >= 13 ? 'live' : 'mint' }, LINE_KIND_NAMES[c.Kind] || '标线'),
          !c.IsBoundary && h('button', {
            type: 'button', className: 'jm-iconbtn', title: segN > 1 ? '删除整条连续涂装' : '删除此标线',
            onClick: e => { stop(e); trigger('JunctionMarkings', 'deleteJunctionCurve', JSON.stringify({ Key: jKey, CurveId: c.Id })); }
          }, TRASH_ICON)
        );
      }),
      ...fList.map((f, fIdx) => {
        const isSel = isCurrent && f.Id === st.SelectedFillerId;
        return h('div', {
          key: 'f-' + f.Id, className: 'jm-acc-child',
          'data-sel': isSel ? '1' : '0',
          onClick: () => trigger('JunctionMarkings', 'selectJunctionFiller', JSON.stringify({ Key: jKey, CurveId: f.Id }))
        },
          h('span', { className: 'jm-rulecard-name' }, `${f.IsFreePoly ? '自由填充' : '导流填充'} #${fIdx + 1}`),
          h('span', { className: 'jm-pill', 'data-tone': 'green' }, `${FILL_KIND_NAMES[f.Kind] || '填充'} ${Math.round(f.AngleDeg || 0)}°`),
          h('button', {
            type: 'button', className: 'jm-iconbtn', title: '仅删除此填充区',
            onClick: e => { stop(e); trigger('JunctionMarkings', 'deleteJunctionFiller', JSON.stringify({ Key: jKey, CurveId: f.Id })); }
          }, TRASH_ICON)
        );
      }),
      ...sList.map((s, sIdx) => h('div', {
        key: 's-' + s.Id, className: 'jm-acc-child'
      },
        h('span', { className: 'jm-rulecard-name' }, `字标/箭头 #${sIdx + 1}`),
        h('span', { className: 'jm-pill', 'data-tone': 'amber' }, s.Kind === 12 ? (s.Text || '文字') : '路面标志'),
        h('button', {
          type: 'button', className: 'jm-iconbtn', title: '仅删除此字标/箭头',
          onClick: e => { stop(e); trigger('JunctionMarkings', 'deleteJunctionSymbol', JSON.stringify({ Key: jKey, CurveId: s.Id })); }
        }, TRASH_ICON)
      ))
    ];
  };

  const scrollToListHead = () => {
    try {
      const m = mainRef.current;
      const lh = listHeadRef.current;
      if (m && lh && m.scrollTop > lh.offsetTop)
        m.scrollTop = Math.max(0, lh.offsetTop - 8);
    } catch {}
  };

  const renderGroupedAccordion = (onlyCurrent = false, wrapCurrentCard = false) => {
    if (onlyCurrent && st.HasJunction && !wrapCurrentCard) {
      return h('div', { key: 'curlist' }, renderRegionChildRows(st.JunctionKey, curves, fillers, symbols, true));
    }
    const visibleAll = junctions.filter(j =>
      j.Key === st.JunctionKey || (j.Items && j.Items.length > 0) || (j.FillerCount || 0) > 0 || (j.SymbolCount || 0) > 0
    );
    const visible = (onlyCurrent && st.HasJunction)
      ? visibleAll.filter(j => j.Key === st.JunctionKey)
      : visibleAll;
    if (visible.length === 0)
      return h('p', { key: 'emp', className: 'jm-empty' }, '还没有配置标线的区域。直接在地图上单击任意路口、环岛或路段即可开始。');
    return h('div', { key: 'jlist' },
      visible.map((j, idx) => {
        const isCurrent = j.Key === st.JunctionKey;
        const open = isGroupExpanded(j.Key);
        const items = j.Items || [];
        const title = (j.DisplayName && j.DisplayName.length > 0)
          ? `${j.DisplayName} · ${j.IsRoadSegment ? `${j.EdgeCount || 1}段` : `${j.ArmCount}口`}`
          : j.IsRoadSegment
            ? `路段/高架 #${idx + 1} · ${j.EdgeCount || 1}段`
            : `${j.IsVanillaRoundabout ? '原版环岛' : j.IsMultiNodeCluster ? `多节点环岛(${j.NodeCount})` : '标准路口'} #${idx + 1} · ${j.ArmCount}口`;
        const isEditingThis = renameKey === j.Key;
        return h('div', { key: j.Key },
          h('div', {
            className: 'jm-rulecard',
            'data-sel': isCurrent ? '1' : '0',
            onClick: () => {
              if (isCurrent) toggleGroupExpand(j.Key);
              else {
                setExpandedKeys({ [j.Key]: true });
                trigger('JunctionMarkings', 'selectJunction', j.Key);
                scrollToListHead();
              }
            }
          },
            h('span', {
              className: 'jm-acc-chev',
              onClick: e => { stop(e); toggleGroupExpand(j.Key); }
            }, svgIcon(13, h('path', { d: open ? 'M6 9l6 6 6-6' : 'M9 6l6 6-6 6' }))),
            h('span', { className: 'jm-rulecard-name' }, title),
            h('span', { className: 'jm-pill', 'data-tone': j.IsRoadSegment ? 'live' : 'mint' }, `${items.length} 项`),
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
          isEditingThis && renderRenameBox(j.Key, j.AutoName),
          open && h('div', { className: 'jm-acc-children' }, renderRegionChildRows(j.Key, items, j.FillerItems, j.SymbolItems, isCurrent))
        );
      })
    );
  };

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

  const renderScopedListHeader = () => {
    const nonEmptyCount = junctions.filter(j =>
      j.Key === st.JunctionKey || (j.Items && j.Items.length > 0) || (j.FillerCount || 0) > 0 || (j.SymbolCount || 0) > 0
    ).length;
    const curTotal = curves.length + fillers.length + symbols.length;
    return h('div', { key: 'lh', ref: listHeadRef, className: 'jm-listhead' },
      h('span', null, showAllRegions ? `全部区域折叠列表 (${nonEmptyCount} 处)` : `当前区域标线 (${curTotal} 项)`),
      h('button', {
        type: 'button',
        className: 'jm-scope-btn',
        onClick: () => setShowAllRegions(v => !v)
      }, showAllRegions ? '只看当前路口' : `查看全部 (${nonEmptyCount})`)
    );
  };

  const chev = h('svg', { 'aria-hidden': true, width: 15, height: 15, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 2, strokeLinecap: 'round', style: { transform: foldOpen ? 'rotate(180deg)' : 'rotate(0deg)' } }, h('path', { d: 'M5 9l7 7 7-7' }));

  const foldSection = h('div', null,
    h('button', { type: 'button', className: 'jm-fold', onClick: () => setFoldOpen(v => !v) }, '图例与快捷操作', chev),
    foldOpen && h('div', { className: 'jm-reveal' },
      h('p', null, '• 支持路口、环岛与普通路段/高架桥：在「总览」可点选道路中段，Shift+单击串选多段连续高架。'),
      h('p', null, '• 首都高样式（双边彩块、彩底白边 >、整车道色带等）支持在路段上直接单击车道一键涂装，并支持 0%–100% 起止裁剪。'),
      h('p', null, '• 常规标线左键点击边界锚点自动生成 C¹ 平滑曲线；Shift+单击放置自由点，Ctrl+单击在线上取点。'),
      h('p', null, '• 快捷键：[ / ] 旋转箭头或文字，Ctrl+Z / Ctrl+Y 撤销重做，Delete 删除选中元素，Esc 关闭工具。'),
      h('p', null, '• 纯外观模块，数据保存在 ModsData/JunctionMarkings/Saves，不写入原版游戏存档。')
    )
  );

  let bodyNodes = [];

  if (tab === 0) {
    const pickFilter = st.PickTargetFilter || 0;
    bodyNodes = [
      h('div', { key: 'hd', className: 'jm-heading' },
        h('h2', null, '路口与路段总览'),
        h('span', { className: 'jm-count' }, `已配置 ${st.TotalJunctions || 0} 处`)
      ),
      h('div', { key: 'pfilter', className: 'jm-quick' },
        [
          { id: 0, label: '智能选区（路口+路段）' },
          { id: 1, label: '仅选路口/环岛' },
          { id: 2, label: '仅选路段/高架' }
        ].map(opt => h('button', {
          key: opt.id, type: 'button', 'aria-pressed': pickFilter === opt.id,
          onClick: () => trigger('JunctionMarkings', 'setPickTargetFilter', opt.id)
        }, opt.label))
      ),
      h('div', { key: 'hero', className: 'jm-hero' },
        h('div', { className: 'jm-artbox' }, h(HeroArt, { tab: 0, st, ls, fb, sb })),
        h('div', { className: 'jm-hero-text' + (st.HasJunction ? '' : ' jm-nocta') },
          h('strong', null, junctionLabel),
          st.HasJunction && h('div', { className: 'jm-pills' },
            st.IsRoadSegment
              ? h('span', { className: 'jm-pill', 'data-tone': 'live' }, `${st.LanePathCount || 0} 条车道`)
              : h('span', { className: 'jm-pill', 'data-tone': 'mint' }, `${st.ArmCount || 0} 入口`),
            h('span', { className: 'jm-pill', 'data-tone': 'green' }, `${st.FaceCount || 0} 闭合区`),
            h('span', { className: 'jm-pill' }, `${st.AnchorCount || 0} 锚点`)
          ),
          h('small', { className: 'jm-desc' }, st.HasJunction
            ? (st.IsRoadSegment
              ? '普通路段/高架模式：Shift+点击相邻路段可串选整段高架，进入画笔可直接一键刷首都高车道。'
              : '纯外观画线，不修改交通规则；Shift+点击邻接节点可扩展环岛集群。')
            : '支持十字/T字路口、环岛以及任意普通路段与高架桥，一键涂装首都高彩色标线。'),
          !st.HasJunction && h('small', { className: 'jm-hint' }, st.StatusHint || '点击地图上任意路口、环岛或道路中段开始编辑')
        ),
        st.HasJunction && h('button', { type: 'button', className: 'jm-cta', onClick: () => trigger('JunctionMarkings', 'deselectJunction') }, '重选区域 ›')
      ),
      st.HasJunction && renameKey === ('hero:' + st.JunctionKey) && renderRenameBox(st.JunctionKey, st.AutoName),
      st.HasJunction && h('div', { key: 'tiles', className: 'jm-tiles' },
        h('div', { className: 'jm-tile' }, h('small', null, '标线/涂装'), h('strong', null, `${curves.length} 条`), h('em', null, `${st.IntersectionCount || 0} 处交点`)),
        h('div', { className: 'jm-tile' }, h('small', null, '闭合填充'), h('strong', null, `${fillers.length} 块`), h('em', null, '曲边精确裁剪')),
        h('div', { className: 'jm-tile' }, h('small', null, '网格顶点'), h('strong', null, (st.VertexCount || 0).toLocaleString()), h('em', null, '3D 坡面贴合'))
      ),
      st.HasJunction && !st.IsRoadSegment && h('button', { key: 'skel', type: 'button', className: 'jm-bigaction', onClick: () => trigger('JunctionMarkings', 'autoSkeleton') },
        svgIcon(16, h('path', { d: 'M12 3v18M3 12h18M6.5 6.5l11 11' })),
        '一键生成标线骨架（斑马线 / 环线 / 导流岛）'
      ),
      st.HasJunction && st.IsRoadSegment && h('button', {
        key: 'shutoGo', type: 'button', className: 'jm-bigaction',
        onClick: () => { setLineCat('shuto'); trigger('JunctionMarkings', 'applyShutoPreset', 'wangan_blue'); }
      },
        svgIcon(16, h('path', { d: 'M4 6h16M4 12h16M4 18h16' })),
        '打开首都高/路段涂装画笔（单击车道一键上色）'
      ),
      st.HasJunction && h('div', { key: 'caps', className: 'jm-caprow' },
        h(CapsuleToggle, {
          on: !!st.HideVanillaLines,
          title: '隐藏原版标线',
          sub: st.HideVanillaLines ? '已隐藏 · 存档自动还原' : '显示原版标线',
          icon: svgIcon(18, h('path', { d: 'M4 19L20 5' }), h('path', { d: 'M4 12h16', strokeDasharray: '3 3' })),
          onToggle: () => trigger('JunctionMarkings', 'setHideVanillaLines', !st.HideVanillaLines)
        }),
        h(CapsuleToggle, {
          on: !!st.HideVanillaArrows,
          title: '隐藏原版箭头',
          sub: st.HideVanillaArrows ? '原版箭头已清理' : '保留原版箭头',
          icon: svgIcon(18, h('path', { d: 'M12 19V5M7 10l5-5 5 5' }), h('path', { d: 'M4 4l16 16', stroke: '#fb7185' })),
          onToggle: () => trigger('JunctionMarkings', 'setHideVanillaArrows', !st.HideVanillaArrows)
        })
      ),
      st.HasJunction && h('div', { key: 'qact', className: 'jm-quick' },
        h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'setMode', 1) }, '去画标线 ›'),
        h('button', { type: 'button', onClick: () => { trigger('JunctionMarkings', 'setTrimEraseMode', true); trigger('JunctionMarkings', 'setMode', 3); } }, 'CAD 剪切 ›'),
        h('button', { type: 'button', style: { display: 'inline-flex', alignItems: 'center', gap: '4rem' }, onClick: () => startRename('hero:' + st.JunctionKey, st.CustomName || st.DisplayName || '') }, EDIT_ICON, '改名'),
        h('button', { type: 'button', className: 'jm-danger', onClick: () => trigger('JunctionMarkings', 'clearActiveJunction') }, '清空当前区域')
      ),
      st.HasJunction
        ? renderScopedListHeader()
        : h('div', { key: 'lh', ref: listHeadRef, className: 'jm-listhead' }, h('span', null, '按路口 / 路段折叠保存列表'), h('small', null, '点展开看标线 · 点子项直达编辑')),
      renderGroupedAccordion(st.HasJunction && !showAllRegions, true),
      foldSection
    ];
  } else if (tab === 3 && st.TrimEraseMode !== false) {
    bodyNodes = [
      h('div', { key: 'hd', className: 'jm-heading' },
        h('h2', null, 'CAD 剪切删除'),
        h('span', { className: 'jm-count' }, `已识别 ${st.IntersectionCount || 0} 处交点`)
      ),
      h('div', { key: 'tmodes', className: 'jm-segbar' },
        h('button', {
          type: 'button', 'aria-pressed': true,
          onClick: () => trigger('JunctionMarkings', 'setTrimEraseMode', true)
        }, '✂ CAD 剪切删除 (TRIM)'),
        h('button', {
          type: 'button', 'aria-pressed': false,
          onClick: () => trigger('JunctionMarkings', 'setTrimEraseMode', false)
        }, '交点分段换线型')
      ),
      h('div', { key: 'hero', className: 'jm-hero' },
        h('div', { className: 'jm-artbox' }, h(HeroArt, { tab: 3, st, ls, fb, sb })),
        h('div', { className: 'jm-hero-text jm-nocta' },
          h('strong', null, '精准按交点切断删除'),
          h('div', { className: 'jm-pills' },
            h('span', { className: 'jm-pill', 'data-tone': 'amber' }, '红亮段即剪切区'),
            h('span', { className: 'jm-pill', 'data-tone': 'mint' }, '快捷键 X')
          ),
          h('small', { className: 'jm-desc' }, st.StatusHint || '悬停任意红亮区段左键切断删除；按住左键可划过连切；Shift+左键自由打断。')
        )
      ),
      h('div', { key: 'guide', className: 'jm-fold-body' },
        h('p', null, '· 左键单击红亮线段：精准切掉两交点之间（或端点到交点）的多余线段，绝不破坏已填好的导流岛。'),
        h('p', null, '· 按住左键划过路面：类似 CAD 栏选剪切，一口气扫除多根出头线头（支持 Ctrl+Z 一键撤销）。'),
        h('p', null, '· 按住 Shift + 左键：在没有交点的任意位置自由打断标线（CAD BREAK），随后左键删掉任意一侧。')
      ),
      h('div', { key: 'qact', className: 'jm-quick' },
        h('button', { type: 'button', disabled: !st.CanUndo, onClick: () => trigger('JunctionMarkings', 'undo') }, '撤销上一刀 (Ctrl+Z)'),
        h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'setMode', 1) }, '返回画标线'),
        h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'setMode', 4) }, '去填导流岛 ›')
      ),
      renderScopedListHeader(),
      renderGroupedAccordion(!showAllRegions),
      foldSection
    ];
  } else if (tab === 1 || tab === 3) {
    const isSeg = tab === 3;
    const cat = LINE_CATS.find(c => c.id === lineCat) || LINE_CATS[0];
    const catItems = cat.items.filter(it => isSeg || !it.segOnly);
    const hex = colorHex(ls.Color);
    const isShutoFull = ls.Kind === 13 || ls.Kind === 14 || ls.Kind === 15 || ls.Kind === 17 || ls.Kind === 18;
    const isShoulderHatch = ls.Kind === 19;
    const isShutoBlock = ls.Kind === 13 || ls.Kind === 16;
    const isDoubleLine = ls.Kind === 3 || ls.Kind === 4 || ls.Kind === 5 || ls.Kind === 6;
    const fromPct = Math.round((st.RuleFromT != null ? st.RuleFromT : 0) * 1000) / 10;
    const toPct = Math.round((st.RuleToT != null ? st.RuleToT : 1) * 1000) / 10;
    const patchRange = (fPct, tPct) => {
      const f = Math.max(0, Math.min(99.4, fPct)) / 100;
      const t = Math.max(f + 0.005, Math.min(1, tPct / 100));
      trigger('JunctionMarkings', 'setRuleRange', JSON.stringify({ FromT: +f.toFixed(4), ToT: +t.toFixed(4) }));
    };
    const flipTitle = ls.Kind === 14 ? '反转 > 箭头行进方向'
      : ls.Kind === 15 ? '绘制两侧白色实边线'
      : ls.Kind === 16 ? '切换单边彩块贴靠侧'
      : ls.Kind === 19 ? '切换斜纹路肩展开侧（左 / 右）'
      : '反转非对称朝向';
    const flipSub = ls.Kind === 14 ? (ls.FlipSide ? '箭头已反向' : '默认顺车流方向')
      : ls.Kind === 15 ? (ls.FlipSide ? '已开启白边实线框' : '纯色车道带（无白边）')
      : ls.Kind === 16 ? '在基准线左侧/右侧之间切换'
      : ls.Kind === 19 ? (ls.FlipSide ? '已切至基准线左侧（外扩向护栏）' : '默认基准线右侧（点此一键换边）')
      : '适用于鲨鱼齿让行三角与实虚线';

    bodyNodes = [
      h('div', { key: 'hd', className: 'jm-heading' },
        h('h2', null, isSeg ? '交点分段换线型' : '曲线与首都高画笔'),
        h('span', { className: 'jm-count' }, isSeg ? `已识别 ${st.IntersectionCount || 0} 处交点` : `${curves.length} 条标线`)
      ),
      isSeg && h('div', { key: 'tmodes', className: 'jm-segbar' },
        h('button', {
          type: 'button', 'aria-pressed': false,
          onClick: () => trigger('JunctionMarkings', 'setTrimEraseMode', true)
        }, '✂ CAD 剪切删除 (TRIM)'),
        h('button', {
          type: 'button', 'aria-pressed': true,
          onClick: () => trigger('JunctionMarkings', 'setTrimEraseMode', false)
        }, '交点分段换线型')
      ),
      h('div', { key: 'hero', className: 'jm-hero' },
        h('div', { className: 'jm-artbox' }, h(HeroArt, { tab, st, ls, fb, sb })),
        h('div', { className: 'jm-hero-text jm-nocta' },
          h('strong', null, isSeg ? '两交点之间独立换线' : (isShutoFull && st.IsRoadSegment ? '首都高一键车道涂装' : 'C¹ 平滑边界锚点连线')),
          h('div', { className: 'jm-pills' },
            h('span', { className: 'jm-pill', 'data-tone': 'mint' }, LINE_KIND_NAMES[ls.Kind] || '标线'),
            h('span', { className: 'jm-pill' }, isShutoFull ? `车道 ${(ls.CrosswalkLength || 3.2).toFixed(2)} m` : `宽 ${(ls.Width || 0.16).toFixed(2)} m`),
            (fromPct > 0 || toPct < 100) && h('span', { className: 'jm-pill', 'data-tone': 'live' }, `${fromPct.toFixed(1)}%–${toPct.toFixed(1)}%`),
            ls.FlipSide && h('span', { className: 'jm-pill', 'data-tone': 'amber' }, ls.Kind === 15 ? '含白边' : '已反转')
          ),
          h('small', { className: 'jm-desc' }, st.StatusHint || (isSeg ? '悬停并单击任意两交点之间的子段即可切换线型。' : '依次单击两个锚点生成 C¹ 曲线；路段模式下选首都高样式可直接单击车道涂装。'))
        )
      ),
      h('div', { key: 'cats', className: 'jm-cattabs', role: 'tablist' },
        LINE_CATS.map(c => h('button', {
          key: c.id, type: 'button', role: 'tab', 'data-k': c.tone,
          'aria-selected': lineCat === c.id,
          onClick: () => {
            setLineCat(c.id);
            const vis = c.items.filter(i => isSeg || !i.segOnly);
            if (vis.length > 0 && !vis.some(i => i.id === ls.Kind)) patchLine({ Kind: vis[0].id });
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
          key: it.id, type: 'button', className: 'jm-stylecard',
          'aria-pressed': ls.Kind === it.id,
          onClick: () => {
            const p = { Kind: it.id };
            if (it.id === 13 || it.id === 16) { p.Width = 0.42; p.DashLength = 0.90; p.GapLength = 1.05; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
            else if (it.id === 14) { p.Width = 0.22; p.GapLength = 4.2; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
            else if (it.id === 15) { p.Width = 0.18; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
            else if (it.id === 17) { p.Width = 0.38; p.GapLength = 1.45; p.SharkBase = 0.50; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
            else if (it.id === 18) { p.Width = 0.34; p.GapLength = 1.65; p.CrosswalkLength = 3.2; p.EndLaneWidth = 0; }
            else if (it.id === 19) { p.Width = 0.16; p.DashLength = 0.28; p.GapLength = 1.25; p.CrosswalkLength = 1.25; p.EndLaneWidth = 0; }
            else if (it.id === 2 || it.id === 4 || it.id === 5 || it.id === 6) {
              if ((ls.Width || 0.16) > 0.28) p.Width = 0.16;
              if ((ls.DashLength || 0) < 0.95) p.DashLength = 2.0;
              if ((ls.GapLength || 0) < 0.95) p.GapLength = 2.0;
            }
            else if (it.id === 7) {
              if ((ls.Width || 0.16) < 0.25) p.Width = 0.36;
              if ((ls.DashLength || 0) < 1.2) p.DashLength = 2.0;
              if ((ls.GapLength || 0) < 1.2) p.GapLength = 2.0;
            }
            else if (it.id >= 1 && it.id <= 7 && (ls.Width || 0.16) > 0.28) { p.Width = 0.16; }
            patchLine(p);
          }
        },
          h('span', { className: 'jm-style-preview' }, linePreviewSvg(it.id, hex)),
          h('span', null, it.label)
        ))
      ),
      !isSeg && (() => {
        const selIdx = st.SelectedCurveId ? curves.findIndex(c => c.Id === st.SelectedCurveId) : -1;
        const strokeN = st.SelectedStrokeCount || 0;
        const picking = !!st.PickExistingMode;
        return h('div', { key: 'tbar', className: 'jm-targetbar', 'data-live': (selIdx >= 0 || picking) ? '1' : '0' },
          h('span', null, picking
            ? '点选标线中：直接单击路面上任意已画标线（右键退出）'
            : selIdx >= 0
              ? (strokeN > 1
                  ? `实时微调连续涂装 (${strokeN} 段同步生效)`
                  : st.AutoSelectedJustDrawn
                    ? `实时微调刚画的 #${selIdx + 1}`
                    : `正在编辑 #${selIdx + 1}`)
              : '画线模式（点起点拉到哪画到哪；Alt+点选改已有线）'),
          h('div', { style: { display: 'flex', alignItems: 'center', flexShrink: 0 } },
            h('button', {
              type: 'button', 'aria-pressed': picking,
              title: '点击后直接在路面上单击任意标线即可选中修改或删除（平时按住 Alt+左键也可触发）',
              onClick: () => trigger('JunctionMarkings', 'setPickExistingMode', !picking)
            }, picking ? '退出点选' : '点选线'),
            h('button', {
              type: 'button',
              title: '进入 CAD 剪切删除模式（快捷键 X）：左键按交点切断删除多余线段',
              onClick: () => { trigger('JunctionMarkings', 'setTrimEraseMode', true); trigger('JunctionMarkings', 'setMode', 3); }
            }, '✂ 剪切'),
            selIdx >= 0 && h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'selectCurve', '') }, '+ 画新线')
          )
        );
      })(),
      !isSeg && renderDoubleLineAlignBar(),
      !isSeg && st.IsRoadSegment && (st.LanePathCount || 0) > 0 && isShutoFull && h('button', {
        key: 'paintall', type: 'button', className: 'jm-bigaction',
        onClick: () => trigger('JunctionMarkings', 'paintAllLanes')
      },
        svgIcon(16, h('path', { d: 'M4 7h16M4 12h16M4 17h16' })),
        `一键涂装全部 ${st.LanePathCount} 条车道（当前样式与起止范围）`
      ),
      h(SwatchBar, { key: 'sw', label: '标准漆色', activeId: ls.Color, showShuto: true, onPick: c => patchLine({ Color: c }) }),
      (isShutoFull || isShoulderHatch) && h('div', { key: 'lanew-group' },
        h(StepperSlider, {
          label: (ls.EndLaneWidth > 0.05)
            ? (isShoulderHatch ? '起点路肩宽度' : '起点车道宽度')
            : (isShoulderHatch ? '斜纹路肩宽度（起点/等宽）' : '车道铺装宽度（起点/等宽）'),
          value: ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2),
          min: isShoulderHatch ? 0.35 : 1.4,
          max: isShoulderHatch ? 4.50 : 5.5,
          step: 0.05,
          homeValue: isShoulderHatch ? 1.25 : 3.2,
          format: v => `${v.toFixed(2)} m`,
          leftTick: isShoulderHatch ? '0.35m' : '1.4m',
          midTick: isShoulderHatch ? '标准 1.25m' : '自动 3.2m',
          rightTick: isShoulderHatch ? '4.50m' : '5.5m',
          onChange: v => patchLine({ CrosswalkLength: v })
        }),
        h(StepperSlider, {
          label: isShoulderHatch ? '终点路肩宽度（拖动可两头独立渐变）' : '终点车道宽度（拖动可两头独立渐变）',
          value: ls.EndLaneWidth > 0.05 ? ls.EndLaneWidth : (ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2)),
          min: isShoulderHatch ? 0.35 : 1.4,
          max: isShoulderHatch ? 4.50 : 5.5,
          step: 0.05,
          homeValue: ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2),
          format: v => (ls.EndLaneWidth > 0.05 ? `${v.toFixed(2)} m · 渐变` : `${v.toFixed(2)} m · 同起点`),
          leftTick: isShoulderHatch ? '0.35m' : '1.4m',
          midTick: '同起点等宽',
          rightTick: isShoulderHatch ? '4.50m' : '5.5m',
          onChange: v => patchLine({ EndLaneWidth: Math.abs(v - (ls.CrosswalkLength || (isShoulderHatch ? 1.25 : 3.2))) < 0.025 ? 0 : v })
        }),
        ls.EndLaneWidth > 0.05 && h('div', { className: 'jm-quick' },
          h('button', { type: 'button', onClick: () => patchLine({ EndLaneWidth: 0 }) }, '恢复两头等宽'),
          h('button', { type: 'button', onClick: () => patchLine({ CrosswalkLength: ls.EndLaneWidth, EndLaneWidth: ls.CrosswalkLength || 3.2 }) }, '对调起终点宽度')
        )
      ),
      h(StepperSlider, {
        key: 'latoff',
        label: '横向位置偏移（单侧贴边微调）',
        value: +(ls.LateralOffset || 0).toFixed(2),
        min: -3.0,
        max: 3.0,
        step: 0.02,
        homeValue: 0,
        format: v => Math.abs(v) < 0.005 ? '0.00 m · 居中' : (v > 0 ? `右偏 +${v.toFixed(2)} m` : `左偏 ${v.toFixed(2)} m`),
        leftTick: '左 -3.0m',
        midTick: '居中 0m',
        rightTick: '右 +3.0m',
        onChange: v => patchLine({ LateralOffset: Math.abs(v) < 0.005 ? 0 : +v.toFixed(2) })
      }),
      isShutoBlock
        ? h(StepperSlider, {
            key: 'bwd', label: '彩块宽度', value: ls.Width >= 0.15 ? ls.Width : 0.42, min: 0.16, max: 0.80, step: 0.02, homeValue: 0.42,
            format: v => `${v.toFixed(2)} m`, leftTick: '0.16m', midTick: '首都高 0.42m', rightTick: '0.80m',
            onChange: v => patchLine({ Width: v })
          })
        : h(StepperSlider, {
            key: 'wd', label: ls.Kind === 14 || ls.Kind === 15 || isShoulderHatch ? '边线宽度' : '单条线宽', value: ls.Width || 0.16, min: 0.08, max: 0.60, step: 0.01, homeValue: 0.16,
            format: v => `${v.toFixed(2)} m`, leftTick: '0.08m', midTick: '原版 0.16m', rightTick: '0.60m',
            onChange: v => patchLine({ Width: v })
          }),
      (isShutoBlock || isShoulderHatch) && h(StepperSlider, {
        key: 'blen',
        label: isShoulderHatch ? '斜纹条宽度' : '彩块长度',
        value: isShoulderHatch ? (ls.DashLength <= 0.90 && ls.DashLength >= 0.10 ? ls.DashLength : 0.28) : (ls.DashLength <= 2.2 ? (ls.DashLength || 0.90) : 0.90),
        min: isShoulderHatch ? 0.10 : 0.40,
        max: isShoulderHatch ? 0.80 : 2.20,
        step: isShoulderHatch ? 0.02 : 0.05,
        homeValue: isShoulderHatch ? 0.28 : 0.90,
        format: v => `${v.toFixed(2)} m`,
        leftTick: isShoulderHatch ? '细 0.10m' : '0.40m',
        midTick: isShoulderHatch ? '首都高 0.28m' : '首都高 0.90m',
        rightTick: isShoulderHatch ? '粗 0.80m' : '2.20m',
        onChange: v => patchLine({ DashLength: v })
      }),
      (ls.Kind === 13 || ls.Kind === 14 || ls.Kind === 16 || ls.Kind === 17 || ls.Kind === 18 || isShoulderHatch) && h(StepperSlider, {
        key: 'sgap', label: ls.Kind === 14 ? '白色 > 箭头间距' : (isShoulderHatch ? '斜纹间距' : (isShutoBlock ? '彩块间隔' : '减速条/锯齿间距')),
        value: ls.GapLength || (ls.Kind === 14 ? 4.2 : isShoulderHatch ? 1.25 : 1.05),
        min: ls.Kind === 14 ? 2.0 : 0.55,
        max: ls.Kind === 14 ? 9.0 : 4.00,
        step: ls.Kind === 14 ? 0.20 : 0.05,
        homeValue: ls.Kind === 14 ? 4.2 : (isShoulderHatch ? 1.25 : (ls.Kind === 17 ? 1.45 : ls.Kind === 18 ? 1.65 : 1.05)),
        format: v => `${v.toFixed(2)} m`,
        leftTick: ls.Kind === 14 ? '密 2.0m' : '密 0.55m',
        midTick: ls.Kind === 14 ? '标准 4.2m' : '标准',
        rightTick: ls.Kind === 14 ? '疏 9.0m' : '疏 4.0m',
        onChange: v => patchLine({ GapLength: v })
      }),
      (ls.Kind === 2 || ls.Kind === 4 || ls.Kind === 5 || ls.Kind === 6 || ls.Kind === 7) && h('div', { key: 'std-dash' },
        h(StepperSlider, {
          label: '虚线段长',
          value: ls.DashLength || 2.0,
          min: 0.30,
          max: 6.00,
          step: 0.10,
          homeValue: 2.0,
          format: v => `${v.toFixed(2)} m`,
          leftTick: '短点 0.3m',
          midTick: '原版 2.0m',
          rightTick: '长段 6.0m',
          onChange: v => patchLine({ DashLength: v })
        }),
        h(StepperSlider, {
          label: '虚线间隔',
          value: ls.GapLength || 2.0,
          min: 0.30,
          max: 8.00,
          step: 0.10,
          homeValue: 2.0,
          format: v => `${v.toFixed(2)} m`,
          leftTick: '密 0.3m',
          midTick: '原版 2.0m',
          rightTick: '疏 8.0m',
          onChange: v => patchLine({ GapLength: v })
        })
      ),
      isDoubleLine && h(StepperSlider, {
        key: 'dgap', label: '双线内间距（黑缝宽度）', value: ls.DoubleGap != null ? ls.DoubleGap : 0.20, min: 0.06, max: 0.45, step: 0.01, homeValue: 0.20,
        format: v => `${v.toFixed(2)} m`, leftTick: '窄 0.06m', midTick: '原版 0.20m', rightTick: '宽 0.45m',
        onChange: v => patchLine({ DoubleGap: v })
      }),
      (!isSeg && (st.IsRoadSegment || !!st.SelectedCurveId || isShutoFull)) && h('div', { key: 'trimbox' },
        h(StepperSlider, {
          label: '起点裁剪位置（0.2% 精调）', value: fromPct, min: 0, max: 99.4, step: 0.2, homeValue: 0,
          format: v => `${v.toFixed(1)}%`, leftTick: '起点 0%', midTick: '50%', rightTick: '99.4%',
          onChange: v => patchRange(v, Math.max(v + 0.6, toPct))
        }),
        h(StepperSlider, {
          label: '终点裁剪位置（0.2% 精调）', value: toPct, min: 0.6, max: 100, step: 0.2, homeValue: 100,
          format: v => `${v.toFixed(1)}%`, leftTick: '0.6%', midTick: '50%', rightTick: '终点 100%',
          onChange: v => patchRange(Math.min(fromPct, v - 0.6), v)
        })
      ),
      h('div', { key: 'flip', className: 'jm-caprow' },
        h(CapsuleToggle, {
          on: !!ls.FlipSide,
          title: flipTitle,
          sub: flipSub,
          icon: svgIcon(18, h('path', { d: 'M7 16l-4-4 4-4M17 8l4 4-4 4M3 12h18' })),
          onToggle: () => patchLine({ FlipSide: !ls.FlipSide })
        }),
        !isSeg && !st.IsRoadSegment && h(CapsuleToggle, {
          on: !!st.ShowSetbackAnchors,
          title: '退后 8m 延伸锚点',
          sub: st.ShowSetbackAnchors ? '已显示紫色后退点 · 可延画路口前实线' : '开启后可在停止线后 8m 处接续画线',
          icon: svgIcon(18, h('path', { d: 'M4 12h16M8 8l-4 4 4 4' }), h('circle', { cx: 18, cy: 12, r: 2, fill: 'currentColor' })),
          onToggle: () => trigger('JunctionMarkings', 'setShowSetbackAnchors', !st.ShowSetbackAnchors)
        })
      ),
      !isSeg && h('div', { key: 'dlcap', className: 'jm-caprow' },
        h(CapsuleToggle, {
          on: !!st.ShowDoubleLineAnchors,
          title: '常显双黄线左右锚点',
          sub: st.ShowDoubleLineAnchors ? '已常显金色左右子锚点 · 可直接点选对齐双黄线' : '默认拉近镜头或鼠标靠近中线时自动显现',
          icon: svgIcon(18, h('path', { d: 'M9 4v16M15 4v16' }), h('circle', { cx: 9, cy: 12, r: 2.2, fill: 'currentColor' }), h('circle', { cx: 15, cy: 12, r: 2.2, fill: 'currentColor' })),
          onToggle: () => trigger('JunctionMarkings', 'setShowDoubleLineAnchors', !st.ShowDoubleLineAnchors)
        })
      ),
      renderScopedListHeader(),
      renderGroupedAccordion(!showAllRegions),
      foldSection
    ];
  } else if (tab === 2) {
    const hasSelCurve = !!(st.SelectedCurveId && curves.some(c => c.Id === st.SelectedCurveId && !c.IsBoundary));
    const lockTan = !!st.BendLockTangent;
    bodyNodes = [
      h('div', { key: 'hd', className: 'jm-heading' },
        h('h2', null, '曲率手柄微调'),
        h('span', { className: 'jm-count' }, lockTan ? '切向平滑锁定' : '360° 自由钢笔')
      ),
      h('div', { key: 'hero', className: 'jm-hero' },
        h('div', { className: 'jm-artbox' }, h(HeroArt, { tab: 2, st, ls, fb, sb })),
        h('div', { className: 'jm-hero-text jm-nocta' },
          h('strong', null, '钢笔级手动兜底塑形'),
          h('div', { className: 'jm-pills' },
            h('span', { className: 'jm-pill', 'data-tone': lockTan ? 'live' : 'amber' }, lockTan ? 'C¹ 切向锁定' : '360° 自由拖拽'),
            h('span', { className: 'jm-pill' }, `${curves.length} 条可调`)
          ),
          h('small', { className: 'jm-desc' }, st.StatusHint || '直接 360° 拖橙色手柄、拉曲线肚子、拖绿色中点，按住 Shift 可临时锁定切向。')
        )
      ),
      h('div', { key: 'lockcap', className: 'jm-caprow' },
        h(CapsuleToggle, {
          on: lockTan,
          title: '手柄锁定路口切向（C¹ 平滑）',
          sub: lockTan ? '已锁定 · 仅调松紧不折角（按 Alt 临时解锁）' : '默认自由 360° 拖拽 · 按住 Shift 可临时锁切向',
          icon: svgIcon(18, h('path', { d: 'M4 17Q12 5 20 17' }), h('circle', { cx: 12, cy: 10, r: 2.2 })),
          onToggle: () => trigger('JunctionMarkings', 'setBendLockTangent', !lockTan)
        })
      ),
      h('div', { key: 'detach', className: 'jm-caprow' },
        h(CapsuleToggle, {
          on: st.BendDetachEndpoint !== false,
          title: '独立挪动选中线端点（自动分离共用点）',
          sub: st.BendDetachEndpoint !== false
            ? '已开启 · 拖洋红端点只挪动当前线（对齐双黄线必备，按住 Shift 沿接缝直滑）'
            : '同步模式 · 拖动边界圆点会带动共用该点的全部标线一起移动',
          icon: svgIcon(18, h('circle', { cx: 7, cy: 12, r: 2.4 }), h('circle', { cx: 17, cy: 12, r: 2.4 }), h('path', { d: 'M10 12h4' })),
          onToggle: () => trigger('JunctionMarkings', 'setBendDetachEndpoint', st.BendDetachEndpoint === false)
        })
      ),
      renderDoubleLineAlignBar(),
      h('button', {
        key: 'split', type: 'button', className: 'jm-bigaction',
        disabled: !hasSelCurve,
        onClick: () => trigger('JunctionMarkings', 'splitCurveMidpoint')
      },
        svgIcon(16, h('path', { d: 'M4 16Q12 6 20 16' }), h('circle', { cx: 12, cy: 11, r: 2.6, fill: 'currentColor' })),
        '在曲线中点拆分加控制点（也可 Ctrl+单击曲线任意处）'
      ),
      h('div', { key: 'qacts', className: 'jm-quick' },
        h('button', {
          type: 'button', disabled: !hasSelCurve,
          'aria-pressed': !!st.SelectedCurveIsStraight,
          onClick: () => trigger('JunctionMarkings', 'toggleCurveStraight')
        }, st.SelectedCurveIsStraight ? '切回贝塞尔曲线' : '一键拉直为直线'),
        h('button', {
          type: 'button', disabled: !hasSelCurve,
          onClick: () => trigger('JunctionMarkings', 'resetCurveHandles')
        }, '重置手柄贴合'),
        h('button', {
          type: 'button', disabled: !(st.CalibratedAnchorCount > 0),
          onClick: () => trigger('JunctionMarkings', 'resetAnchorOffsets')
        }, `重置锚点校准${st.CalibratedAnchorCount > 0 ? ` (${st.CalibratedAnchorCount})` : ''}`)
      ),
      h('div', { key: 'hint', className: 'jm-pickhint' }, '小技巧：① 直接按住任意黄/蓝/绿边界圆点即可自由拖拽校准位置（保存有效）；② 拖橙色手柄或曲线肚子塑形；③ 松手后关联的导流岛网格会自动重新裁剪。'),
      h('div', { key: 'lh', className: 'jm-listhead' }, h('span', null, '当前路口曲线'), h('small', null, '点击显示控制柄')),
      curves.length === 0
        ? h('p', { key: 'emp', className: 'jm-empty' }, '暂无可调曲线，请先在「曲线连线」中画线或一键生成骨架。')
        : h('div', { key: 'clist' },
            curves.map((c, idx) => h('div', {
              key: c.Id, className: 'jm-rulecard',
              'data-sel': c.Id === st.SelectedCurveId ? '1' : '0',
              onClick: () => trigger('JunctionMarkings', 'selectCurve', c.Id)
            },
              h('span', { className: 'jm-rulecard-name' }, `${c.IsBoundary ? '路缘边界' : '标线曲线'} #${idx + 1}`),
              h('span', { className: 'jm-pill', 'data-tone': 'mint' }, LINE_KIND_NAMES[c.Kind] || '标线'),
              !c.IsBoundary && h('button', {
                type: 'button', className: 'jm-iconbtn', title: '删除此曲线',
                onClick: e => { stop(e); trigger('JunctionMarkings', 'deleteCurve', c.Id); }
              }, TRASH_ICON)
            ))
          ),
      foldSection
    ];
  } else if (tab === 4) {
    const freePoly = !!st.FreePolyFillMode;
    const fpCount = st.FreePolyVertexCount || 0;
    bodyNodes = [
      h('div', { key: 'hd', className: 'jm-heading' },
        h('h2', null, '闭合曲边区域填充'),
        h('span', { className: 'jm-count' }, freePoly ? `自由点选 (${fpCount} 顶点)` : `识别到 ${st.FaceCount || 0} 块闭合区`)
      ),
      h('div', { key: 'fmodes', className: 'jm-segbar' },
        h('button', {
          type: 'button', 'aria-pressed': !freePoly,
          onClick: () => trigger('JunctionMarkings', 'setFreePolyFillMode', false)
        }, '自动识别闭合区'),
        h('button', {
          type: 'button', 'aria-pressed': freePoly,
          onClick: () => trigger('JunctionMarkings', 'setFreePolyFillMode', true)
        }, '自由点选多边形（补缺口）')
      ),
      freePoly && h('div', { key: 'fpbar', className: 'jm-quick' },
        h('button', { type: 'button', disabled: fpCount < 3, onClick: () => trigger('JunctionMarkings', 'commitFreePolyFill') }, `完成填充 (${fpCount}角 · 右键/Enter)`),
        h('button', { type: 'button', disabled: fpCount === 0, onClick: () => trigger('JunctionMarkings', 'popFreePolyPoint') }, '撤回上一点'),
        h('button', { type: 'button', disabled: fpCount === 0, onClick: () => trigger('JunctionMarkings', 'clearFreePolyFill') }, '清空重画')
      ),
      h('div', { key: 'hero', className: 'jm-hero' },
        h('div', { className: 'jm-artbox' }, h(HeroArt, { tab: 4, st, ls, fb, sb })),
        h('div', { className: 'jm-hero-text jm-nocta' },
          h('strong', null, freePoly ? '自由手点补填任意三角形/缺口' : '单击任意封闭曲边区填充'),
          h('div', { className: 'jm-pills' },
            h('span', { className: 'jm-pill', 'data-tone': 'mint' }, FILL_KIND_NAMES[fb.Kind] || '斜纹导流'),
            h('span', { className: 'jm-pill' }, `宽 ${(fb.StripeWidth || 0.40).toFixed(2)}m · 距 ${(fb.StripeSpacing || 0.95).toFixed(2)}m`)
          ),
          h('small', { className: 'jm-desc' }, st.StatusHint || (freePoly
            ? '依次单击缺口各角（自动吸附锚点/交点/线边，按住 Alt 自由取点），点回黄圈起点或右键即刻填满！'
            : 'DCEL 自动识别曲线围成的最小封闭面，条纹严格裁剪在曲边内。'))
        )
      ),
      h('div', { key: 'cats', className: 'jm-cattabs', role: 'tablist' },
        FILL_TYPES.map(f => h('button', {
          key: f.id, type: 'button', role: 'tab', 'data-k': f.tone,
          'aria-selected': fb.Kind === f.id,
          onClick: () => patchFill({ Kind: f.id })
        }, f.label))
      ),
      h('div', { key: 'presets', className: 'jm-quick' },
        h('button', {
          type: 'button',
          'aria-pressed': fb.Kind === 3 && (fb.StripeWidth || 0.4) <= 0.16,
          onClick: () => patchFill({ Kind: 3, StripeWidth: 0.12, StripeSpacing: 1.15, AngleDeg: 45, DrawBorder: true, BorderWidth: 0.14 })
        }, '细密菱形网'),
        h('button', {
          type: 'button',
          'aria-pressed': fb.Kind === 1 && (fb.StripeWidth || 0.4) <= 0.18,
          onClick: () => patchFill({ Kind: 1, StripeWidth: 0.14, StripeSpacing: 0.90, AngleDeg: 45, DrawBorder: true, BorderWidth: 0.15 })
        }, '细斜纹导流'),
        h('button', {
          type: 'button',
          'aria-pressed': fb.Kind === 1 && (fb.StripeWidth || 0.4) >= 0.35,
          onClick: () => patchFill({ Kind: 1, StripeWidth: 0.40, StripeSpacing: 0.95, AngleDeg: 45, DrawBorder: true, BorderWidth: 0.18 })
        }, '粗斜纹导流'),
        fb.Kind !== 0 && h('button', {
          type: 'button',
          onClick: () => trigger('JunctionMarkings', 'autoAlignFiller')
        }, '自动对准尖角'),
        fb.Kind !== 0 && h('button', {
          type: 'button',
          onClick: () => patchFill({ AngleDeg: (Math.round(fb.AngleDeg || 0) + 180) % 360 })
        }, '反向 180°')
      ),
      h(SwatchBar, { key: 'sw', label: '填充标准色', activeId: fb.Color, showShuto: true, onPick: c => patchFill({ Color: c, BorderColor: c }) }),
      fb.Kind !== 0 && h(StepperSlider, {
        key: 'swd', label: '条纹线宽（越细越精致）', value: fb.StripeWidth || 0.40, min: 0.06, max: 0.60, step: 0.02, homeValue: 0.14,
        format: v => `${v.toFixed(2)} m`, leftTick: '极细 0.06m', midTick: '细网 0.14m', rightTick: '粗条 0.60m',
        onChange: v => patchFill({ StripeWidth: v })
      }),
      fb.Kind !== 0 && h(StepperSlider, {
        key: 'spc', label: '条纹间距（越小越密）', value: fb.StripeSpacing || 0.95, min: 0.45, max: 2.60, step: 0.05, homeValue: 1.15,
        format: v => `${v.toFixed(2)} m`, leftTick: '高密 0.45m', midTick: '标准 1.15m', rightTick: '稀疏 2.6m',
        onChange: v => patchFill({ StripeSpacing: v })
      }),
      fb.Kind !== 0 && h(StepperSlider, {
        key: 'ang', label: fb.Kind === 2 ? 'V 型尖端朝向（1° 精调）' : '条纹角度（1° 精调）', value: ((Math.round(fb.AngleDeg || 45) % 360) + 360) % 360, min: 0, max: 359, step: 1, homeValue: 45,
        format: v => `${Math.round(v)}°`, leftTick: '0°', midTick: '180°', rightTick: '359°',
        onChange: v => patchFill({ AngleDeg: v })
      }),
      h('div', { key: 'bdr', className: 'jm-caprow' },
        h(CapsuleToggle, {
          on: !!fb.DrawBorder,
          title: '绘制外圈实线边框',
          sub: fb.DrawBorder ? `实线封边已开启（宽 ${(fb.BorderWidth || 0.16).toFixed(2)}m）` : '仅保留内部填充条纹',
          icon: svgIcon(18, h('polygon', { points: '12,4 20,19 4,19' })),
          onToggle: () => patchFill({ DrawBorder: !fb.DrawBorder })
        })
      ),
      fb.DrawBorder && h(StepperSlider, {
        key: 'bwd', label: '外框线宽', value: fb.BorderWidth || 0.16, min: 0.08, max: 0.40, step: 0.02, homeValue: 0.14,
        format: v => `${v.toFixed(2)} m`, leftTick: '0.08m', midTick: '标准 0.14m', rightTick: '0.40m',
        onChange: v => patchFill({ BorderWidth: v })
      }),
      h(StepperSlider, {
        key: 'hof', label: '高架桥面贴合微调（防沉底）', value: +(fb.HeightOffset || 0).toFixed(3), min: 0, max: 0.15, step: 0.005, homeValue: 0,
        format: v => v <= 0.001 ? '0.0 cm · 自动' : `+${(v * 100).toFixed(1)} cm`,
        leftTick: '自动 0cm', midTick: '+7.5cm', rightTick: '+15cm',
        onChange: v => patchFill({ HeightOffset: +v.toFixed(3) })
      }),
      h('div', { key: 'lh', className: 'jm-listhead' }, h('span', null, '已填充区域'), h('small', null, '点击修改参数')),
      fillers.length === 0
        ? h('p', { key: 'emp', className: 'jm-empty' }, '暂无已填充区域。将鼠标移到曲线围成的封闭区域内单击即可填充。')
        : h('div', { key: 'flist' },
            fillers.map((f, idx) => h('div', {
              key: f.Id, className: 'jm-rulecard',
              'data-sel': f.Id === st.SelectedFillerId ? '1' : '0',
              onClick: () => trigger('JunctionMarkings', 'selectFiller', f.Id)
            },
              h('span', { className: 'jm-rulecard-name' }, `${FILL_KIND_NAMES[f.Kind] || '填充区'} #${idx + 1}`),
              h('span', { className: 'jm-pill', 'data-tone': 'mint' }, `${Math.round(f.AngleDeg || 0)}°`),
              f.DrawBorder && h('span', { className: 'jm-pill', 'data-tone': 'green' }, '实线框'),
              h('button', {
                type: 'button', className: 'jm-iconbtn', title: '删除此填充',
                onClick: e => { stop(e); trigger('JunctionMarkings', 'deleteFiller', f.Id); }
              }, TRASH_ICON)
            ))
          ),
      foldSection
    ];
  } else if (tab === 5) {
    const cat = SYMBOL_CATS.find(c => c.id === symCat) || SYMBOL_CATS[0];
    const hex = colorHex(sb.Color);
    bodyNodes = [
      h('div', { key: 'hd', className: 'jm-heading' },
        h('h2', null, '路面箭头与矢量文字'),
        h('span', { className: 'jm-count' }, 'TrueType 字库')
      ),
      h('div', { key: 'hero', className: 'jm-hero' },
        h('div', { className: 'jm-artbox' }, h(HeroArt, { tab: 5, st, ls, fb, sb })),
        h('div', { className: 'jm-hero-text jm-nocta' },
          h('strong', null, sb.Kind === 12 ? `矢量文字：${sb.Text || 'BUS'}` : `符号：${SYMBOL_KIND_NAMES[sb.Kind] || '箭头'}`),
          h('div', { className: 'jm-pills' },
            h('span', { className: 'jm-pill', 'data-tone': 'mint' }, `长 ${(sb.Length || 3.5).toFixed(1)} m`),
            h('span', { className: 'jm-pill' }, '[ / ] 旋转')
          ),
          h('small', { className: 'jm-desc' }, st.StatusHint || '靠近标线时自动对齐切向；文字直读系统字库，支持中英文。')
        )
      ),
      h('div', { key: 'cats', className: 'jm-cattabs', role: 'tablist' },
        SYMBOL_CATS.map(c => h('button', {
          key: c.id, type: 'button', role: 'tab', 'data-k': c.tone,
          'aria-selected': symCat === c.id,
          onClick: () => { setSymCat(c.id); patchSym({ Kind: c.items[0].id }); }
        }, c.label))
      ),
      symCat === 'text'
        ? h('div', { key: 'tbox', style: { marginBottom: '8rem' } },
            h('input', {
              className: 'jm-input', value: sb.Text || '', placeholder: '支持中日英文字，如 止まれ / 徐行 / 合流注意 / BUS',
              onKeyDown: stop,
              onChange: e => patchSym({ Kind: 12, Text: e.target.value })
            }),
            h('div', { className: 'jm-quick' },
              ['止まれ', '徐行', '合流注意', '速度落せ', '出口', '湾岸線', 'BUS', 'STOP', 'SLOW', '停', '慢', '60'].map(w => createElement('button', {
                key: w, type: 'button', 'aria-pressed': sb.Text === w,
                onClick: () => patchSym({ Kind: 12, Text: w })
              }, w))
            )
          )
        : h('div', { key: 'grid', className: 'jm-cardgrid' },
            cat.items.map(it => h('button', {
              key: it.id, type: 'button', className: 'jm-stylecard',
              'aria-pressed': sb.Kind === it.id,
              onClick: () => patchSym({ Kind: it.id })
            },
              h('span', { className: 'jm-style-preview' }, symPreviewSvg(it.id, hex)),
              h('span', null, it.label)
            ))
          ),
      h(SwatchBar, { key: 'sw', label: '符号标准色', activeId: sb.Color, showShuto: true, onPick: c => patchSym({ Color: c }) }),
      h('div', { key: 'rot', className: 'jm-quick' },
        h('button', { type: 'button', onClick: () => patchSym({ YawOffsetDeg: (((sb.YawOffsetDeg || 0) - 15) + 360) % 360 }) }, '左转 15°'),
        h('button', { type: 'button', onClick: () => patchSym({ YawOffsetDeg: ((sb.YawOffsetDeg || 0) + 15) % 360 }) }, '右转 15°'),
        h('button', { type: 'button', onClick: () => patchSym({ YawOffsetDeg: ((sb.YawOffsetDeg || 0) + 180) % 360 }) }, '反向 180°'),
        h('button', { type: 'button', 'aria-pressed': Math.abs(sb.YawOffsetDeg || 0) < 1, onClick: () => patchSym({ YawOffsetDeg: 0 }) }, `顺车道 (${Math.round(sb.YawOffsetDeg || 0)}°)`)
      ),
      h(StepperSlider, {
        key: 'sz', label: '符号 / 标字长度', value: sb.Length || 3.5, min: 1.5, max: 6.5, step: 0.25, homeValue: 3.5,
        format: v => `${v.toFixed(1)} m`, leftTick: '1.5m', midTick: '标准 3.5m', rightTick: '6.5m',
        onChange: v => patchSym({ Length: v, Width: +(v * 0.46).toFixed(2) })
      }),
      h('div', { key: 'lh', className: 'jm-listhead' }, h('span', null, '已放置符号'), h('small', null, '点击右侧删除')),
      symbols.length === 0
        ? h('p', { key: 'emp', className: 'jm-empty' }, '暂无已放置符号。直接在路口路面单击放置，按 [ / ] 调整角度。')
        : h('div', { key: 'slist' },
            symbols.map((s, idx) => h('div', { key: s.Id, className: 'jm-rulecard' },
              h('span', { className: 'jm-rulecard-name' }, `${s.Kind === 12 ? `文字 "${s.Text || 'BUS'}"` : (SYMBOL_KIND_NAMES[s.Kind] || '符号')} #${idx + 1}`),
              h('span', { className: 'jm-pill', 'data-tone': 'mint' }, (COLORS.find(c => c.id === s.Color) || COLORS[0]).label),
              h('button', {
                type: 'button', className: 'jm-iconbtn', title: '删除此符号',
                onClick: e => { stop(e); trigger('JunctionMarkings', 'deleteSymbol', s.Id); }
              }, TRASH_ICON)
            ))
          ),
      foldSection
    ];
  } else {
    // Bottom-pinned Storage & Recovery tab
    bodyNodes = [
      h('div', { key: 'hd', className: 'jm-heading' },
        h('h2', null, '外置存档与恢复'),
        h('span', { className: 'jm-count' }, '零存档污染')
      ),
      h('div', { key: 'hero', className: 'jm-hero' },
        h('div', { className: 'jm-artbox' }, h(HeroArt, { tab: 'storage', st, ls, fb, sb })),
        h('div', { className: 'jm-hero-text jm-nocta' },
          h('strong', null, 'ModsData 独立外置存储'),
          h('div', { className: 'jm-pills' },
            h('span', { className: 'jm-pill', 'data-tone': 'green' }, `共 ${st.TotalJunctions || 0} 处路口`),
            h('span', { className: 'jm-pill', 'data-tone': 'mint' }, st.SaveStatus || '就绪')
          ),
          h('small', { className: 'jm-desc' }, '配置保存在 ModsData/JunctionMarkings/Saves/*.json，绝不污染原版游戏存档，卸载无残留。')
        )
      ),
      h('button', { key: 'save', type: 'button', className: 'jm-bigaction', onClick: () => trigger('JunctionMarkings', 'saveNow') }, '立即保存当前城市外置画线数据'),
      h('div', { key: 'lh', className: 'jm-listhead' }, h('span', null, '当前路口 JSON 导入 / 导出'), h('small', null, '可跨存档复制')),
      h('textarea', {
        key: 'ta', className: 'jm-textarea',
        value: importText || st.ExportedJson || '',
        onKeyDown: stop,
        onChange: e => setImportText(e.target.value),
        placeholder: '选中路口后点击下方「导出」或粘贴 JSON 配置...'
      }),
      h('div', { key: 'jact', className: 'jm-quick' },
        h('button', { type: 'button', onClick: () => { setImportText(''); trigger('JunctionMarkings', 'exportJson'); } }, '导出当前路口 JSON'),
        h('button', { type: 'button', 'aria-pressed': true, disabled: !st.HasJunction, onClick: () => trigger('JunctionMarkings', 'importJson', importText || st.ExportedJson || '') }, '应用 JSON 到当前路口')
      ),
      h('div', { key: 'rh', className: 'jm-listhead' }, h('span', null, '原版安全还原'), h('small', null, '随时一键恢复')),
      h('div', { key: 'rst', className: 'jm-rulecard', onClick: () => trigger('JunctionMarkings', 'restoreAllVanilla') },
        h('span', { className: 'jm-rulecard-name' }, '恢复全城所有原版路口标线与箭头'),
        h('span', { className: 'jm-pill', 'data-tone': 'rose' }, '立即恢复')
      ),
      h('div', { key: 'langh', className: 'jm-listhead' },
        h('span', null, '多语言与自定义翻译'),
        h('small', null, st.Locale ? `${st.Locale} · 跟随游戏语言` : '跟随游戏语言')
      ),
      h('div', { key: 'langact', className: 'jm-quick' },
        h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'exportLangTemplate') }, '导出翻译模板'),
        h('button', { type: 'button', onClick: () => trigger('JunctionMarkings', 'openLangFolder') }, '打开语言文件夹')
      ),
      foldSection
    ];
  }

  const shellPosStyle = position
    ? { left: position.x + 'px', top: position.y + 'px', maxHeight: 'calc(100vh - ' + (position.y + 12) + 'px)' }
    : { left: '12px', top: dock.top + 'px', maxHeight: Math.max(280, dock.bottom - dock.top) + 'px' };

  return h('div', { className: 'jm-root' + (theme === 'vanilla' ? ' jm-theme-vanilla' : '') },
    h('style', null, STYLES),
    h('div', {
      ref: panelRef, className: 'jm-shell', role: 'dialog', 'aria-label': '交通标线画家',
      style: shellPosStyle, onMouseDown: stop, onMouseUp: stop, onClick: stop
    },
      h('div', { className: 'jm-header', onMouseDown: startDrag },
        h('div', { className: 'jm-brand' },
          h('div', { className: 'jm-brand-icon' }, h('img', { src: ICON_SRC, alt: '' })),
          h('strong', { className: 'jm-brand-title' }, '交通标线画家')
        ),
        h('div', { className: 'jm-header-right', onMouseDown: stop },
          h('button', {
            type: 'button', className: 'jm-hdr-btn',
            title: st.HideGuides ? '恢复显示锚点与辅助线 (H)' : '隐藏全部锚点与辅助线预览 (H)',
            'aria-pressed': !!st.HideGuides,
            disabled: !st.HasJunction,
            onClick: () => trigger('JunctionMarkings', 'toggleHideGuides')
          }, st.HideGuides ? EYE_OFF_ICON : EYE_ICON),
          h('button', { type: 'button', className: 'jm-hdr-btn', title: '撤销 (Ctrl+Z)', disabled: !st.CanUndo, onClick: () => trigger('JunctionMarkings', 'undo') }, UNDO_ICON),
          h('button', { type: 'button', className: 'jm-hdr-btn', title: '重做 (Ctrl+Y)', disabled: !st.CanRedo, onClick: () => trigger('JunctionMarkings', 'redo') }, REDO_ICON),
          h('div', { className: 'jm-themeswitch', role: 'group', 'aria-label': '面板配色' },
            [['candy', '紫色糖果'], ['vanilla', '原版风格']].map(([k, n]) =>
              h('button', { key: k, type: 'button', 'aria-pressed': theme === k, onClick: pickTheme(k) }, h('i', { 'data-k': k }), n))
          ),
          h('button', { type: 'button', className: 'jm-hdr-btn', title: '关闭 (Esc)', onClick: () => trigger('JunctionMarkings', 'toggleTool') }, '×')
        )
      ),
      h('div', { className: 'jm-body' },
        h('nav', { className: 'jm-rail', 'aria-label': '画线模式' },
          h('span', { className: 'jm-tongue', 'aria-hidden': true, 'data-edge': isFirst ? 'top' : isLast ? 'bottom' : '', style: tongueStyle },
            h('i', null, h('b', null)),
            h('i', null, h('b', null))
          ),
          topRail.map((m, idx) => h(Tooltip, { key: m.id, tooltip: m.label },
            h('button', {
              type: 'button',
              className: 'jm-module' + (idx === 0 ? ' jm-first' : ''),
              'aria-label': m.label,
              'aria-pressed': !storageOpen && tab === m.id,
              disabled: m.id !== 0 && !st.HasJunction,
              onClick: () => selectRail(m.id)
            }, RAIL_ICONS[m.id])
          )),
          h('div', { className: 'jm-rail-gap' }),
          h(Tooltip, { tooltip: '外置存档与恢复' },
            h('button', {
              type: 'button', className: 'jm-module',
              'aria-label': '外置存档与恢复', 'aria-pressed': storageOpen,
              onClick: () => selectRail('storage')
            }, RAIL_ICONS.storage)
          )
        ),
        h('div', { ref: mainRef, className: 'jm-main', style: { borderTopLeftRadius: isFirst ? '0rem' : '12rem', borderBottomLeftRadius: isLast ? '0rem' : '12rem' } },
          st.Toast && h('div', { className: 'jm-toast' }, st.Toast),
          ...bodyNodes
        )
      )
    )
  );
}

export default function register(moduleRegistry) {
  moduleRegistry.append('GameTopLeft', ToolbarButton);
  moduleRegistry.append('Game', StudioPanel);
}
export const hasCSS = false;

"""生成 README 演示图用的 HTML 示意图（中英文各一套）。

只需要跑一次；改文案或布局后重跑，再用 headless 浏览器渲染成 PNG。
"""
import pathlib

OUT = pathlib.Path(__file__).parent / "demo"
OUT.mkdir(exist_ok=True)

BASE_CSS = """
  * { box-sizing: border-box; margin: 0; padding: 0; }
  html, body { background: transparent; }
  body {
    font-family: 'Segoe UI Variable Text', 'Segoe UI', 'Microsoft YaHei', sans-serif;
    -webkit-font-smoothing: antialiased;
    color: #FFFFFF;
  }
  .win {
    background: #1E1E1E;
    border: 1px solid rgba(255,255,255,0.15);
    border-radius: 12px;
    box-shadow: 0 10px 30px rgba(0,0,0,0.42);
    display: flex; flex-direction: column;
    overflow: hidden;
  }
  .titlebar { height: 38px; display: flex; align-items: center; flex: none; padding: 0 6px 0 14px; }
  .titlebar .t { font-size: 12.5px; font-weight: 600; }
  .titlebar .actions { margin-left: auto; display: flex; gap: 2px; }
  .ibtn { width: 26px; height: 26px; display: flex; align-items: center; justify-content: center; color: #B4B4B4; }
  .sep-line { height: 1px; background: rgba(255,255,255,0.10); margin: 4px 6px; }
  .menu {
    background: #2A2A2A;
    border: 1px solid rgba(255,255,255,0.14);
    border-radius: 8px; padding: 2px;
    box-shadow: 0 10px 28px rgba(0,0,0,0.55);
  }
  .mi { padding: 7px 10px; margin: 1px 0; border-radius: 5px; font-size: 12px; }
  .mi.hover { background: #3A3A3A; }
"""


def page(css: str, body: str, w: int, h: int) -> str:
    return f"""<!doctype html>
<html><head><meta charset="utf-8"><style>
  html, body {{ width: {w}px; height: {h}px; }}
{css}
</style></head>
<body>{body}</body></html>"""


# ---------------- 缩略图（SVG 示意图，不是纯色块） ----------------

def thumb(kind: str, w: int, h: int) -> str:
    inner = {
        # 截图：深色窗口 + 红黄绿三个圆点 + 几行内容
        "screen": """
          <rect width="62" height="48" fill="#171B20"/>
          <rect x="0" y="0" width="62" height="9" fill="#2B3037"/>
          <circle cx="6" cy="4.5" r="1.8" fill="#E06C6C"/>
          <circle cx="11.5" cy="4.5" r="1.8" fill="#D8B25E"/>
          <circle cx="17" cy="4.5" r="1.8" fill="#63B87A"/>
          <rect x="5" y="14" width="28" height="4" rx="1.5" fill="#3F4753"/>
          <rect x="5" y="22" width="52" height="3.4" rx="1.4" fill="#343A43"/>
          <rect x="5" y="28.5" width="46" height="3.4" rx="1.4" fill="#343A43"/>
          <rect x="5" y="35" width="36" height="3.4" rx="1.4" fill="#343A43"/>
          <rect x="5" y="41.5" width="18" height="4" rx="1.5" fill="#60CDFF" opacity="0.75"/>
        """,
        # 照片：冷色天空 + 远山 + 落日
        "photo": """
          <rect width="62" height="48" fill="#22344A"/>
          <rect width="62" height="26" fill="#2C4460"/>
          <circle cx="46" cy="13" r="6" fill="#E7C078" opacity="0.92"/>
          <path d="M0 34 L14 20 L25 33 L34 25 L62 44 L62 48 L0 48 Z" fill="#1B2A3B"/>
          <path d="M0 42 L12 33 L24 42 L36 36 L62 48 L0 48 Z" fill="#131E29"/>
        """,
        # 人像：背景 + 头肩剪影
        "portrait": """
          <rect width="62" height="48" fill="#2A3340"/>
          <rect width="62" height="18" fill="#33404F"/>
          <circle cx="31" cy="19" r="9" fill="#8FA3B8"/>
          <path d="M14 48 C14 36 22 31 31 31 C40 31 48 36 48 48 Z" fill="#7C90A6"/>
        """,
        # 代码：深色底 + 彩色语法行
        "code": """
          <rect width="62" height="48" fill="#1E2126"/>
          <rect x="6" y="9" width="12" height="2.8" rx="1" fill="#C792EA"/>
          <rect x="20" y="9" width="18" height="2.8" rx="1" fill="#82AAFF"/>
          <rect x="40" y="9" width="9" height="2.8" rx="1" fill="#F78C6C"/>
          <rect x="10" y="16" width="16" height="2.8" rx="1" fill="#82AAFF"/>
          <rect x="28" y="16" width="22" height="2.8" rx="1" fill="#637777"/>
          <rect x="10" y="23" width="9" height="2.8" rx="1" fill="#C792EA"/>
          <rect x="21" y="23" width="14" height="2.8" rx="1" fill="#ADDB66" opacity="0.85"/>
          <rect x="10" y="30" width="26" height="2.8" rx="1" fill="#637777"/>
          <rect x="10" y="37" width="18" height="2.8" rx="1" fill="#82AAFF"/>
        """,
        # 文档：纸张 + 折角 + 灰行
        "doc": """
          <rect width="62" height="48" fill="#262A30"/>
          <path d="M18 7 L38 7 L44 13 L44 41 L18 41 Z" fill="#41474F"/>
          <path d="M38 7 L38 13 L44 13 Z" fill="#565D66"/>
          <rect x="22" y="17" width="18" height="2.6" rx="1" fill="#6A727C"/>
          <rect x="22" y="23" width="14" height="2.4" rx="1" fill="#565D66"/>
          <rect x="22" y="28" width="18" height="2.4" rx="1" fill="#565D66"/>
          <rect x="22" y="33" width="10" height="2.4" rx="1" fill="#565D66"/>
        """,
    }[kind]

    return (f'<svg width="{w}" height="{h}" viewBox="0 0 62 48" preserveAspectRatio="xMidYMid slice" '
            f'style="display:block">{inner}</svg>')


# ---------------- 主面板 ----------------

MAIN_CSS = BASE_CSS + """
  .topbar { height: 42px; display: flex; align-items: center; padding: 0 8px 0 10px; flex: none; }
  .search {
    height: 30px; padding: 0 4px; min-width: 26px;
    background: #2A2A2A; border: 1px solid rgba(255,255,255,0.12);
    border-radius: 8px; display: flex; align-items: center; flex: 1; margin-right: 10px;
  }
  .search .ph { font-size: 12px; color: #8A8A8A; margin-left: 8px; }
  .top-actions { display: flex; gap: 2px; }
  .tabs { display: flex; align-items: center; padding: 0 6px 4px 8px; position: relative; flex: none; }
  .tab { width: 44px; height: 34px; border-radius: 6px; display: flex; align-items: center; justify-content: center; color: rgba(180,180,180,0.6); }
  .tab.on { color: #FFFFFF; }
  .tab.trash { margin-left: auto; }
  .indicator { position: absolute; left: 21px; bottom: 0; width: 18px; height: 2px; border-radius: 1px; background: #60CDFF; }
  .list { flex: 1; padding: 2px 8px 0 12px; overflow: hidden; }
  .card {
    height: 72px; margin-bottom: 6px; border-radius: 9px;
    background: #2A2A2A; border: 1px solid transparent;
    display: grid; grid-template-columns: auto 1fr auto; align-items: center;
  }
  .card.sel { background: #3A3A3A; border-color: #60CDFF; }
  .thumb { width: 60px; height: 60px; margin-left: 10px; position: relative; flex: none; }
  .thumb .img {
    position: absolute; left: 0; top: 8px; width: 52px; height: 52px;
    border-radius: 7px; background: linear-gradient(135deg,#4a6a8a,#2b3f55);
    border: 1px solid rgba(255,255,255,0.08);
  }
  .thumb .stack1, .thumb .stack2 {
    position: absolute; width: 52px; height: 52px; border-radius: 7px;
    background: #383838;
  }
  .thumb .stack1 { left: 8px; top: 8px; opacity: 0.45; }
  .thumb .stack2 { left: 4px; top: 4px; opacity: 0.75; }
  .thumb .glyph { position: absolute; left: 0; top: 8px; width: 52px; height: 52px; display: flex; align-items: center; justify-content: center; }
  .badge {
    position: absolute; right: 0; bottom: 0; min-width: 18px; height: 16px;
    border-radius: 8px; background: #60CDFF; color: #151515;
    font-size: 9.5px; font-weight: 600; display: flex; align-items: center; justify-content: center;
    padding: 0 5px;
  }
  .body { padding: 0 4px 0 10px; min-width: 0; }
  .body .title { font-size: 12.5px; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .body .sub { font-size: 11px; color: #B4B4B4; margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .body .meta { font-size: 9.5px; color: #8A8A8A; margin-top: 3px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .actions { display: flex; flex-direction: column; gap: 2px; padding: 5px 5px 0 0; }
  .actions .ibtn { width: 22px; height: 22px; }
  .statusbar { height: 30px; display: flex; align-items: center; padding: 0 14px; flex: none; font-size: 10.5px; color: #8A8A8A; }
  .statusbar .count { margin-left: auto; }
"""

SEARCH_ICON = """<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#8A8A8A" stroke-width="1.5" stroke-linecap="round"><path d="M4.5 10.5 A6 6 0 1 1 16.5 10.5 A6 6 0 1 1 4.5 10.5 M15.3 15.3 L20 20"/></svg>"""

GEAR_ICON = """<svg width="15" height="15" viewBox="0 0 24 24" fill="#B4B4B4"><path fill-rule="evenodd" d="M19.14 12.94 A7.07 7.07 0 0 0 19.2 12 A7.07 7.07 0 0 0 19.14 11.06 L21.17 9.48 A0.49 0.49 0 0 0 21.29 8.87 L19.37 5.55 A0.488 0.488 0 0 0 18.78 5.33 L16.39 6.29 A7.03 7.03 0 0 0 14.77 5.35 L14.41 2.81 A0.484 0.484 0 0 0 13.93 2.4 L10.09 2.4 A0.484 0.484 0 0 0 9.61 2.81 L9.25 5.35 A7.03 7.03 0 0 0 7.63 6.29 L5.24 5.33 A0.488 0.488 0 0 0 4.65 5.55 L2.73 8.87 A0.49 0.49 0 0 0 2.85 9.48 L4.88 11.06 A7.07 7.07 0 0 0 4.82 12 A7.07 7.07 0 0 0 4.88 12.94 L2.85 14.52 A0.49 0.49 0 0 0 2.73 15.13 L4.65 18.45 A0.488 0.488 0 0 0 5.24 18.67 L7.63 17.71 A7.03 7.03 0 0 0 9.25 18.65 L9.61 21.19 A0.484 0.484 0 0 0 10.09 21.6 L13.93 21.6 A0.484 0.484 0 0 0 14.41 21.19 L14.77 18.65 A7.03 7.03 0 0 0 16.39 17.71 L18.78 18.67 A0.488 0.488 0 0 0 19.37 18.45 L21.29 15.13 A0.49 0.49 0 0 0 21.17 14.52 Z M12 15.6 A3.6 3.6 0 1 1 15.6 12 A3.6 3.6 0 0 1 12 15.6 Z"/></svg>"""

BROOM_ICON = """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linecap="round"><path d="M20.5 3 L12.5 11 M12.5 11 L15.5 13.5 M15.5 13.5 A10 10 0 0 0 2 17.5 M2 17.5 L12.5 11"/></svg>"""

CLOSE_ICON = """<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linecap="round"><path d="M5 5 L19 19 M19 5 L5 19"/></svg>"""

PIN_ICON = """<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="#8A8A8A" stroke-width="1.5" stroke-linejoin="round"><path d="M9 3.5 L15 3.5 L14 9 L17 12.5 L7 12.5 L10 9 Z M12 12.5 L12 20.5"/></svg>"""

MORE_ICON = """<svg width="15" height="15" viewBox="0 0 24 24" fill="#B4B4B4"><circle cx="4" cy="12" r="1.6"/><circle cx="12" cy="12" r="1.6"/><circle cx="20" cy="12" r="1.6"/></svg>"""

FOLDER_GLYPH = """<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="#9AA4B2" stroke-width="1.5" stroke-linejoin="round"><path d="M3 7 A2 2 0 0 1 5 5 L9 5 L11 7.5 L19 7.5 A2 2 0 0 1 21 9.5 L21 17 A2 2 0 0 1 19 19 L5 19 A2 2 0 0 1 3 17 Z"/></svg>"""

TABS = """
      <div class="tab on"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#FFFFFF" stroke-width="1.5"><path d="M4 4 L11 4 L11 11 L4 11 Z M13 4 L20 4 L20 11 L13 11 Z M4 13 L11 13 L11 20 L4 20 Z M13 13 L20 13 L20 20 L13 20 Z"/></svg></div>
      <div class="tab"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linecap="round"><path d="M5 6 L19 6 M12 6 L12 19"/></svg></div>
      <div class="tab"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linejoin="round"><path d="M4 6 A2 2 0 0 1 6 4 L18 4 A2 2 0 0 1 20 6 L20 18 A2 2 0 0 1 18 20 L6 20 A2 2 0 0 1 4 18 Z M4 16 L9 11 L13 15 M13 15 L16 12 L20 16"/></svg></div>
      <div class="tab"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linejoin="round"><path d="M3 7 A2 2 0 0 1 5 5 L9 5 L11 7.5 L19 7.5 A2 2 0 0 1 21 9.5 L21 17 A2 2 0 0 1 19 19 L5 19 A2 2 0 0 1 3 17 Z"/></svg></div>
      <div class="tab"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linejoin="round"><path d="M12 3.6 L14.5 8.9 L20.3 9.6 L16 13.6 L17.2 19.4 L12 16.5 L6.8 19.4 L8 13.6 L3.7 9.6 L9.5 8.9 Z"/></svg></div>
      <div class="tab trash"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M4 7 L20 7 M9 7 L9 4.5 L15 4.5 L15 7 M6.5 7 L7.4 19.5 L16.6 19.5 L17.5 7 M10 10.5 L10 16.5 M14 10.5 L14 16.5"/></svg></div>
      <div class="indicator"></div>
"""


def main_body(t: dict) -> str:
    cards = f"""
      <div class="card sel">
        <div class="body" style="padding-left:10px">
          <div class="title">{t['c1_title']}</div>
          <div class="sub">{t['c1_sub']}</div>
          <div class="meta">{t['c1_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{MORE_ICON}</div></div>
      </div>

      <div class="card">
        <div class="thumb">
          <div class="stack1"></div><div class="stack2"></div>
          <div class="img" style="overflow:hidden;border:none">{thumb("screen", 52, 52)}</div>
          <div class="badge">3</div>
        </div>
        <div class="body">
          <div class="title">{t['c2_title']}</div>
          <div class="sub">{t['c2_sub']}</div>
          <div class="meta">{t['c2_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{MORE_ICON}</div></div>
      </div>

      <div class="card">
        <div class="thumb">
          <div class="stack1"></div><div class="stack2"></div>
          <div class="img" style="background:#333333"></div>
          <div class="glyph">{FOLDER_GLYPH}</div>
          <div class="badge">4</div>
        </div>
        <div class="body">
          <div class="title">{t['c3_title']}</div>
          <div class="sub">{t['c3_sub']}</div>
          <div class="meta">{t['c3_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{MORE_ICON}</div></div>
      </div>

      <div class="card">
        <div class="body" style="padding-left:10px">
          <div class="title">{t['c4_title']}</div>
          <div class="meta" style="margin-top:6px">{t['c4_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{MORE_ICON}</div></div>
      </div>

      <div class="card">
        <div class="body" style="padding-left:10px">
          <div class="title">{t['c5_title']}</div>
          <div class="meta" style="margin-top:6px">{t['c5_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{MORE_ICON}</div></div>
      </div>
    """

    return f"""
  <div class="win" style="width:372px;height:560px">
    <div class="topbar">
      <div class="search">{SEARCH_ICON}<span class="ph">{t['search']}</span></div>
      <div class="top-actions"><div class="ibtn">{GEAR_ICON}</div><div class="ibtn">{BROOM_ICON}</div><div class="ibtn">{CLOSE_ICON}</div></div>
    </div>
    <div class="tabs">{TABS}</div>
    <div class="list">{cards}</div>
    <div class="statusbar"><span>{t['status']}</span><span class="count">{t['count']}</span></div>
  </div>
"""


MAIN_ZH = {
    "search": "搜索历史…",
    "c1_title": "会议纪要 — 四季度复盘",
    "c1_sub": "周五前把构建发出去，先确认指标口径再…",
    "c1_meta": "文本 · 5 分钟前 · 420 字符",
    "c2_title": "截图 2026-12-11 023012.png 等 3 张图片",
    "c2_sub": r"C:\Users\22170\Pictures\Screenshots",
    "c2_meta": "图片 · 12 分钟前 · 3 张图片",
    "c3_title": "invoice.xlsx 等 4 项",
    "c3_sub": r"D:\Work\2026\结算 等 4 项",
    "c3_meta": "文件与文件夹 · 1 小时前 · 4 项",
    "c4_title": "构建产物在 build 目录，发布前先跑一遍单元测试",
    "c4_sub": "文本 · 2 小时前 · 26 字符",
    "c4_meta": "文本 · 2 小时前 · 26 字符",
    "c5_title": "git rebase -i HEAD~3",
    "c5_sub": "文本 · 3 小时前 · 21 字符",
    "c5_meta": "文本 · 3 小时前 · 21 字符",
    "status": "图片缓存 12.4 MB",
    "count": "107 / 193 项",
}

MAIN_EN = {
    "search": "Search history…",
    "c1_title": "Meeting notes — Q4 review",
    "c1_sub": "Ship the build by Friday. Confirm the metrics first…",
    "c1_meta": "Text · 5 min ago · 420 chars",
    "c2_title": "Screenshot 2026-12-11 023012.png and 3 images",
    "c2_sub": r"C:\Users\22170\Pictures\Screenshots",
    "c2_meta": "Images · 12 min ago · 3 images",
    "c3_title": "invoice.xlsx and 4 items",
    "c3_sub": r"D:\Work\2026\statements and 4 items",
    "c3_meta": "Files & folders · 1 hour ago · 4 items",
    "c4_title": "Build output goes to build/, run tests first",
    "c4_sub": "Text · 2 hours ago · 46 chars",
    "c4_meta": "Text · 2 hours ago · 46 chars",
    "c5_title": "git rebase -i HEAD~3",
    "c5_sub": "Text · 3 hours ago · 21 chars",
    "c5_meta": "Text · 3 hours ago · 21 chars",
    "status": "Image cache 12.4 MB",
    "count": "107 / 193",
}

# ---------------- 设置 ----------------

SETTINGS_CSS = BASE_CSS + """
  .body { padding: 10px 18px 18px; overflow: hidden; }
  .sec { font-size: 12px; font-weight: 600; margin-top: 14px; }
  .hint { font-size: 10.5px; color: #8A8A8A; margin: 3px 0 8px; }
  .segs { display: flex; gap: 6px; margin-bottom: 6px; flex-wrap: wrap; }
  .seg {
    height: 28px; min-width: 62px; padding: 0 12px;
    border: 1px solid rgba(255,255,255,0.12); border-radius: 6px;
    display: flex; align-items: center; justify-content: center; font-size: 12px;
  }
  .seg.on { border-color: #4CC2FF; background: rgba(76,194,255,0.12); }
  .row { display: flex; align-items: center; margin-top: 12px; }
  .row .t { font-size: 12px; font-weight: 600; }
  .row .d { font-size: 10.5px; color: #8A8A8A; margin-top: 2px; }
  .row .grow { flex: 1; }
  .sw { width: 36px; height: 20px; border-radius: 10px; background: #4CC2FF; position: relative; flex: none; }
  .sw::after { content: ''; position: absolute; right: 2px; top: 2px; width: 16px; height: 16px; border-radius: 50%; background: #fff; }
  .sw.off { background: #3A3A3A; }
  .sw.off::after { right: auto; left: 2px; }
  .inline { display: flex; align-items: center; gap: 6px; margin-top: 2px; }
  .input { height: 28px; width: 64px; border: 1px solid rgba(255,255,255,0.14); border-radius: 6px;
           display: flex; align-items: center; justify-content: center; font-size: 12px; }
  .unit { font-size: 12px; }
  .tail { font-size: 10.5px; color: #8A8A8A; }
"""


def settings_body(t: dict) -> str:
    return f"""
  <div class="win" style="width:430px;height:730px">
    <div class="titlebar">
      <div class="t">{t['title']}</div>
      <div class="actions"><div class="ibtn">{CLOSE_ICON}</div></div>
    </div>
    <div class="body">
      <div class="sec" style="margin-top:0">{t['language']}</div>
      <div class="hint">{t['languageHint']}</div>
      <div class="segs"><div class="seg on">{t['langZh']}</div><div class="seg">{t['langEn']}</div></div>

      <div class="sec">{t['theme']}</div>
      <div class="hint">{t['themeHint']}</div>
      <div class="segs"><div class="seg">{t['themeSystem']}</div><div class="seg">{t['themeLight']}</div><div class="seg on">{t['themeDark']}</div></div>

      <div class="sec">{t['hotkey']}</div>
      <div class="hint">{t['hotkeyHint']}</div>
      <div class="segs"><div class="seg on">Alt + V</div><div class="seg">Ctrl + Shift + V</div><div class="seg">Ctrl + Alt + V</div></div>

      <div class="row">
        <div><div class="t">{t['startup']}</div><div class="d">{t['startupHint']}</div></div>
        <div class="grow"></div><div class="sw"></div>
      </div>

      <div class="row">
        <div><div class="t">{t['winv']}</div><div class="d">{t['winvHint']}</div></div>
        <div class="grow"></div><div class="sw off"></div>
      </div>

      <div class="sec">{t['batch']}</div>
      <div class="hint">{t['batchHint']}</div>
      <div class="segs"><div class="seg">5</div><div class="seg">10</div><div class="seg on">20</div><div class="seg">50</div></div>

      <div class="sec">{t['cleanup']}</div>
      <div class="hint">{t['cleanupHint']}</div>
      <div class="inline">
        <span class="unit">{t['retention']}</span>
        <div class="input">30</div>
        <span class="unit">{t['days']}</span>
        <span class="tail">{t['retentionHint']}</span>
      </div>

      <div class="row">
        <div><div class="t">{t['clearOnStartup']}</div><div class="d">{t['clearOnStartupHint']}</div></div>
        <div class="grow"></div><div class="sw off"></div>
      </div>
    </div>
  </div>
"""

SETTINGS_ZH = {
    "title": "设置",
    "language": "语言",
    "languageHint": "界面语言，立即生效。",
    "langZh": "中文",
    "langEn": "English",
    "theme": "主题",
    "themeHint": "跟随系统，或强制使用浅色、深色。",
    "themeSystem": "跟随系统",
    "themeLight": "浅色",
    "themeDark": "深色",
    "hotkey": "快捷键",
    "hotkeyHint": "打开面板的全局热键。被其他程序占用时会自动换用下一个。",
    "startup": "开机启动",
    "startupHint": "登录 Windows 后自动在后台运行。",
    "winv": "接管 Win + V",
    "winvHint": "让系统自带的剪贴板快捷键让位，改为打开 OatClipboard。",
    "batch": "展开文件时每批数量",
    "batchHint": "展开窗口先加载这么多个，点省略号（或滚到底）继续加载。",
    "cleanup": "历史清理",
    "cleanupHint": "超过保留天数的未置顶条目会自动移入回收站。",
    "retention": "保留",
    "days": "天",
    "retentionHint": "0 表示不按时间清理",
    "clearOnStartup": "启动时清空历史",
    "clearOnStartupHint": "每次启动把未置顶的条目移入回收站，仍可恢复。",
}

SETTINGS_EN = {
    "title": "Settings",
    "language": "Language",
    "languageHint": "Takes effect immediately.",
    "langZh": "中文",
    "langEn": "English",
    "theme": "Theme",
    "themeHint": "Follow the system, or force light or dark.",
    "themeSystem": "System",
    "themeLight": "Light",
    "themeDark": "Dark",
    "hotkey": "Shortcut",
    "hotkeyHint": "Global hotkey to open the panel. Falls back to the next one if taken.",
    "startup": "Run at login",
    "startupHint": "Start in the background after you sign in to Windows.",
    "winv": "Take over Win + V",
    "winvHint": "Make Explorer's clipboard shortcut stand down and open OatClipboard instead.",
    "batch": "Files per batch",
    "batchHint": "The window loads this many files first; click the ellipsis (or scroll to the end) for more.",
    "cleanup": "History cleanup",
    "cleanupHint": "Unpinned entries past the retention period move to Trash automatically.",
    "retention": "Keep",
    "days": "days",
    "retentionHint": "0 means never clean by age",
    "clearOnStartup": "Clear history on start",
    "clearOnStartupHint": "Move unpinned entries to Trash at every launch. Still restorable.",
}

# ---------------- 展开文件 ----------------

GALLERY_CSS = BASE_CSS + """
  .grid { flex: 1; padding: 6px 10px 6px 14px; display: flex; flex-wrap: wrap; align-content: flex-start; }
  .tile {
    width: 104px; height: 124px; margin: 0 8px 8px 0;
    border-radius: 8px; background: #2A2A2A; border: 1px solid transparent;
    display: flex; flex-direction: column; overflow: hidden;
  }
  .tile.on { border: 1.5px solid #4CC2FF; background: rgba(76,194,255,0.10); }
  .tile .img { height: 92px; display: flex; align-items: center; justify-content: center; }
  .tile .ph { width: 62px; height: 48px; border-radius: 4px; background: linear-gradient(135deg,#4a6a8a,#2b3f55); }
  .tile .ph.gray { background: #3A3A3A; }
  .tile .nm { font-size: 10px; color: #A8A8A8; padding: 0 6px 4px; height: 32px; display: flex; align-items: center; }
  .status { height: 30px; display: flex; align-items: center; padding: 0 14px; font-size: 10.5px; color: #8A8A8A; flex: none; }
  .menu-wrap { position: absolute; left: 236px; top: 322px; width: 176px; }
"""


def gallery_body(t: dict) -> str:
    return f"""
  <div style="position:relative;width:430px;height:560px">
    <div class="win" style="width:430px;height:560px">
      <div class="titlebar">
        <div class="t">{t['title']}</div>
        <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{CLOSE_ICON}</div></div>
      </div>
      <div class="grid">
        <div class="tile on"><div class="img">{thumb("portrait", 62, 48)}</div><div class="nm">avatar.jpg</div></div>
        <div class="tile on"><div class="img">{thumb("photo", 62, 48)}</div><div class="nm">cover.png</div></div>
        <div class="tile on"><div class="img">{thumb("screen", 62, 48)}</div><div class="nm">shot-01.jpg</div></div>
        <div class="tile"><div class="img">{thumb("doc", 62, 48)}</div><div class="nm">README.md</div></div>
        <div class="tile"><div class="img">{thumb("code", 62, 48)}</div><div class="nm">build.bat</div></div>
        <div class="tile"><div class="img">{thumb("code", 62, 48)}</div><div class="nm">oats.json</div></div>
        <div class="tile"><div class="img">{thumb("doc", 62, 48)}</div><div class="nm">notes.txt</div></div>
      </div>
      <div class="status">{t['status']}</div>
    </div>

    <div class="menu menu-wrap">
      <div class="mi hover">{t['paste']}</div>
      <div class="mi">{t['open']}</div>
      <div class="sep-line"></div>
      <div class="mi">{t['saveAs']}</div>
      <div class="mi">{t['remove']}</div>
    </div>
  </div>
"""

GALLERY_ZH = {
    "title": "OatClipboard · avatar.jpg 等 5 张图片",
    "status": "已选 3 项",
    "paste": "粘贴",
    "open": "打开",
    "saveAs": "另存为…",
    "remove": "从记录中移除",
}

GALLERY_EN = {
    "title": "OatClipboard · avatar.jpg and 5 images",
    "status": "3 selected",
    "paste": "Paste",
    "open": "Open",
    "saveAs": "Save as…",
    "remove": "Remove from record",
}


def write(name: str, html: str) -> None:
    (OUT / name).write_text(html, encoding="utf-8")
    print("written", name)


write("main-zh.html", page(MAIN_CSS, main_body(MAIN_ZH), 372, 560))
write("main-en.html", page(MAIN_CSS, main_body(MAIN_EN), 372, 560))
write("settings-zh.html", page(SETTINGS_CSS, settings_body(SETTINGS_ZH), 430, 730))
write("settings-en.html", page(SETTINGS_CSS, settings_body(SETTINGS_EN), 430, 730))
write("gallery-zh.html", page(GALLERY_CSS, gallery_body(GALLERY_ZH), 430, 560))
write("gallery-en.html", page(GALLERY_CSS, gallery_body(GALLERY_EN), 430, 560))

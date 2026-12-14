"""生成 README 演示图用的 HTML 示意图（中英文各一套）。

只需要跑一次；改文案或布局后重跑，再用 headless 浏览器渲染成 PNG。
"""
import datetime as dt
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
    position: relative;
    overflow: hidden;
  }
  .titlebar { height: 38px; display: flex; align-items: center; flex: none; padding: 0 6px 0 14px; }
  .titlebar .t { font-size: 12.5px; font-weight: 600; }
  .titlebar .actions { margin-left: auto; display: flex; gap: 2px; }
  .ibtn { width: 26px; height: 26px; display: flex; align-items: center; justify-content: center; color: #B4B4B4; }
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
    height: 30px; width: 250px; padding: 0 4px;
    background: #2A2A2A; border: 1px solid rgba(255,255,255,0.12);
    border-radius: 8px; display: flex; align-items: center;
  }
  .search .ph { font-size: 12px; color: #8A8A8A; margin-left: 8px; }
  .top-actions { margin-left: auto; display: flex; gap: 2px; }
  .tabs { display: flex; align-items: center; padding: 0 6px 4px 8px; position: relative; flex: none; }
  .tab { width: 44px; height: 34px; border-radius: 6px; display: flex; align-items: center; justify-content: center; }
  .tab-right { margin-left: auto; display: flex; }
  .indicator { position: absolute; left: 21px; bottom: 0; width: 18px; height: 2px; border-radius: 1px; background: #60CDFF; }
  .list { flex: 1; padding: 2px 8px 0 12px; overflow: hidden; }
  .card {
    height: 72px; margin-bottom: 6px; border-radius: 9px;
    background: #2A2A2A; border: 1px solid transparent;
    display: grid; grid-template-columns: auto 1fr auto; align-items: center;
  }
  .card.plain { grid-template-columns: 1fr auto; }
  .card.sel { background: #3A3A3A; border-color: #60CDFF; }
  .day {
    height: 40px; border-radius: 6px; display: flex; align-items: center;
    padding: 0 8px 0 6px; background: #383838;
  }
  .day.first { background: transparent; }
  .day .chev { width: 10px; height: 10px; margin: 0 6px; }
  .day .t { font-size: 12px; font-weight: 600; color: #B4B4B4; }
  .day .n { margin-left: auto; font-size: 10.5px; color: #8A8A8A; }
  .thumb { width: 60px; height: 60px; margin-left: 10px; position: relative; flex: none; }
  .thumb .stack1, .thumb .stack2 {
    position: absolute; width: 52px; height: 52px; border-radius: 7px; background: #383838;
  }
  .thumb .stack1 { left: 8px; top: 8px; opacity: 0.45; }
  .thumb .stack2 { left: 4px; top: 4px; opacity: 0.75; }
  .thumb .img {
    position: absolute; left: 0; top: 0; width: 52px; height: 52px;
    border-radius: 7px; overflow: hidden; background: #383838;
  }
  .thumb .glyph { position: absolute; left: 0; top: 0; width: 52px; height: 52px; display: flex; align-items: center; justify-content: center; }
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
  .ctx {
    position: absolute; right: 10px; top: 396px; min-width: 132px; z-index: 7;
    background: #2B2B2B; border: 1px solid rgba(255,255,255,0.15); border-radius: 8px;
    padding: 4px; box-shadow: 0 10px 24px rgba(0,0,0,0.45);
    white-space: nowrap;
  }
  .ctx .mi { height: 30px; border-radius: 6px; display: flex; align-items: center; padding: 0 8px; font-size: 12px; }
  .ctx .mi.hot { background: rgba(255,255,255,0.08); }
"""

SEARCH_ICON = """<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#8A8A8A" stroke-width="1.5" stroke-linecap="round"><path d="M4.5 10.5 A6 6 0 1 1 16.5 10.5 A6 6 0 1 1 4.5 10.5 M15.3 15.3 L20 20"/></svg>"""

GEAR_ICON = """<svg width="15" height="15" viewBox="0 0 24 24" fill="#B4B4B4"><path fill-rule="evenodd" d="M19.14 12.94 A7.07 7.07 0 0 0 19.2 12 A7.07 7.07 0 0 0 19.14 11.06 L21.17 9.48 A0.49 0.49 0 0 0 21.29 8.87 L19.37 5.55 A0.488 0.488 0 0 0 18.78 5.33 L16.39 6.29 A7.03 7.03 0 0 0 14.77 5.35 L14.41 2.81 A0.484 0.484 0 0 0 13.93 2.4 L10.09 2.4 A0.484 0.484 0 0 0 9.61 2.81 L9.25 5.35 A7.03 7.03 0 0 0 7.63 6.29 L5.24 5.33 A0.488 0.488 0 0 0 4.65 5.55 L2.73 8.87 A0.49 0.49 0 0 0 2.85 9.48 L4.88 11.06 A7.07 7.07 0 0 0 4.82 12 A7.07 7.07 0 0 0 4.88 12.94 L2.85 14.52 A0.49 0.49 0 0 0 2.73 15.13 L4.65 18.45 A0.488 0.488 0 0 0 5.24 18.67 L7.63 17.71 A7.03 7.03 0 0 0 9.25 18.65 L9.61 21.19 A0.484 0.484 0 0 0 10.09 21.6 L13.93 21.6 A0.484 0.484 0 0 0 14.41 21.19 L14.77 18.65 A7.03 7.03 0 0 0 16.39 17.71 L18.78 18.67 A0.488 0.488 0 0 0 19.37 18.45 L21.29 15.13 A0.49 0.49 0 0 0 21.17 14.52 Z M12 15.6 A3.6 3.6 0 1 1 15.6 12 A3.6 3.6 0 0 1 12 15.6 Z"/></svg>"""

BROOM_ICON = """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linecap="round"><path d="M20.5 3 L12.5 11 M12.5 11 L15.5 13.5 M15.5 13.5 A10 10 0 0 0 2 17.5 M2 17.5 L12.5 11"/></svg>"""

CLOSE_ICON = """<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linecap="round"><path d="M5 5 L19 19 M19 5 L5 19"/></svg>"""

PIN_ICON = """<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="#8A8A8A" stroke-width="1.5" stroke-linejoin="round"><path d="M9 3.5 L15 3.5 L14 9 L17 12.5 L7 12.5 L10 9 Z M12 12.5 L12 20.5"/></svg>"""

PIN_FILLED = """<svg width="15" height="15" viewBox="0 0 24 24" fill="#60CDFF" stroke="#60CDFF" stroke-width="1.5" stroke-linejoin="round"><path d="M9 3.5 L15 3.5 L14 9 L17 12.5 L7 12.5 L10 9 Z M12 12.5 L12 20.5"/></svg>"""

MORE_ICON = """<svg width="15" height="15" viewBox="0 0 24 24" fill="#B4B4B4"><circle cx="4" cy="12" r="1.6"/><circle cx="12" cy="12" r="1.6"/><circle cx="20" cy="12" r="1.6"/></svg>"""

FOLDER_GLYPH = """<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="#9AA4B2" stroke-width="1.5" stroke-linejoin="round"><path d="M3 7 A2 2 0 0 1 5 5 L9 5 L11 7.5 L19 7.5 A2 2 0 0 1 21 9.5 L21 17 A2 2 0 0 1 19 19 L5 19 A2 2 0 0 1 3 17 Z"/></svg>"""

CALENDAR_ICON = """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M4 7 A2 2 0 0 1 6 5 L18 5 A2 2 0 0 1 20 7 L20 19 A2 2 0 0 1 18 21 L6 21 A2 2 0 0 1 4 19 Z M4 10 L20 10 M8 3 L8 7 M16 3 L16 7 M8 14 L8.01 14 M12 14 L12.01 14 M16 14 L16.01 14 M8 17.5 L8.01 17.5 M12 17.5 L12.01 17.5"/></svg>"""

TABS_LEFT = [
    """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="{c}" stroke-width="1.5"><path d="M4 4 L11 4 L11 11 L4 11 Z M13 4 L20 4 L20 11 L13 11 Z M4 13 L11 13 L11 20 L4 20 Z M13 13 L20 13 L20 20 L13 20 Z"/></svg>""",
    """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="{c}" stroke-width="1.5" stroke-linecap="round"><path d="M5 6 L19 6 M12 6 L12 19"/></svg>""",
    """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="{c}" stroke-width="1.5" stroke-linejoin="round"><path d="M4 6 A2 2 0 0 1 6 4 L18 4 A2 2 0 0 1 20 6 L20 18 A2 2 0 0 1 18 20 L6 20 A2 2 0 0 1 4 18 Z M4 16 L9 11 L13 15 M13 15 L16 12 L20 16"/></svg>""",
    """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="{c}" stroke-width="1.5" stroke-linejoin="round"><path d="M3 7 A2 2 0 0 1 5 5 L9 5 L11 7.5 L19 7.5 A2 2 0 0 1 21 9.5 L21 17 A2 2 0 0 1 19 19 L5 19 A2 2 0 0 1 3 17 Z"/></svg>""",
    """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="{c}" stroke-width="1.5" stroke-linejoin="round"><path d="M12 3.6 L14.5 8.9 L20.3 9.6 L16 13.6 L17.2 19.4 L12 16.5 L6.8 19.4 L8 13.6 L3.7 9.6 L9.5 8.9 Z"/></svg>""",
]
TRASH_ICON_TMPL = """<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="{c}" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M4 7 L20 7 M9 7 L9 4.5 L15 4.5 L15 7 M6.5 7 L7.4 19.5 L16.6 19.5 L17.5 7 M10 10.5 L10 16.5 M14 10.5 L14 16.5"/></svg>"""


def tabs(active: str = "all") -> str:
    """active 为 all 或 trash；指示条跟着选中的那个走。"""
    left = "".join(
        f'<div class="tab">{icon.format(c="#FFFFFF" if active == "all" and i == 0 else "#B4B4B4")}</div>'
        for i, icon in enumerate(TABS_LEFT))
    trash_color = "#FFFFFF" if active == "trash" else "#B4B4B4"
    indicator_left = 335 if active == "trash" else 21
    return f"""
      {left}
      <div class="tab-right">
        <div class="tab">{CALENDAR_ICON}</div>
        <div class="tab">{TRASH_ICON_TMPL.format(c=trash_color)}</div>
      </div>
      <div class="indicator" style="left:{indicator_left}px"></div>
    """

CHEVRON_DOWN = """<svg class="chev" style="transform:rotate(90deg)" viewBox="0 0 24 24" fill="none" stroke="#8A8A8A" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="M8 5 L15 12 L8 19"/></svg>"""
CHEVRON_RIGHT = """<svg class="chev" viewBox="0 0 24 24" fill="none" stroke="#8A8A8A" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="M8 5 L15 12 L8 19"/></svg>"""


def history_cards(t: dict) -> str:
    return f"""
      <div class="card plain sel">
        <div class="body">
          <div class="title">{t['c1_title']}</div>
          <div class="sub">{t['c1_sub']}</div>
          <div class="meta">{t['c1_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{PIN_FILLED}</div><div class="ibtn">{MORE_ICON}</div></div>
      </div>

      <div class="day">
        {CHEVRON_DOWN}
        <div class="t">{t['today']}</div>
        <div class="n">{t['today_count']}</div>
      </div>

      <div class="card">
        <div class="thumb">
          <div class="stack1"></div><div class="stack2"></div>
          <div class="img">{thumb("photo", 52, 52)}</div>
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
          <div class="img">{thumb("screen", 52, 52)}</div>
          <div class="badge">9</div>
        </div>
        <div class="body">
          <div class="title">{t['c3_title']}</div>
          <div class="sub">{t['c3_sub']}</div>
          <div class="meta">{t['c3_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{MORE_ICON}</div></div>
      </div>

      <div class="card plain">
        <div class="body">
          <div class="title">{t['c4_title']}</div>
          <div class="sub">{t['c4_sub']}</div>
          <div class="meta">{t['c4_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{MORE_ICON}</div></div>
      </div>

      <div class="day">
        {CHEVRON_RIGHT}
        <div class="t">{t['yesterday']}</div>
        <div class="n">{t['yesterday_count']}</div>
      </div>

      <div class="day">
        {CHEVRON_RIGHT}
        <div class="t">{t['earlier']}</div>
        <div class="n">{t['earlier_count']}</div>
      </div>
    """


def main_body(t: dict) -> str:
    return window_shell(t, list_html=history_cards(t))


MAIN_ZH = {
    "search": "搜索历史…",
    "c1_title": "季度复盘与发布安排",
    "c1_sub": "周五前完成构建与回归测试；发布前确认搜索、日期分组和备份策略。",
    "c1_meta": "文本 · 4 分钟前 · 41 字符",
    "today": "今天",
    "today_count": "3 项",
    "c2_title": "cover.png 等 3 张图片",
    "c2_sub": r"C:\Users\22170\Pictures\Screenshots 等 3 项",
    "c2_meta": "图片 · 12 分钟前 · 3 张图片",
    "c3_title": "shot-01.png 等 9 项",
    "c3_sub": r"D:\Work\2026\结算 等 9 项",
    "c3_meta": "文件与文件夹 · 55 分钟前 · 9 项",
    "c4_title": "git rebase -i HEAD~3",
    "c4_sub": "整理最近三次提交，确认后再推送。",
    "c4_meta": "文本 · 1 小时前 · 37 字符",
    "yesterday": "昨天",
    "yesterday_count": "7 项",
    "earlier": "12月12日",
    "earlier_count": "5 项",
    "status": "图片缓存 12.4 MB",
    "count": "21 项",
}

MAIN_EN = {
    "search": "Search history…",
    "c1_title": "Quarterly review and release plan",
    "c1_sub": "Finish the build and regression tests by Friday; verify search, day groups and backups.",
    "c1_meta": "Text · 4 min ago · 137 chars",
    "today": "Today",
    "today_count": "3 items",
    "c2_title": "cover.png and 3 images",
    "c2_sub": r"C:\Users\me\Pictures\Screenshots and 3 items",
    "c2_meta": "Images · 12 min ago · 3 images",
    "c3_title": "shot-01.png and 9 items",
    "c3_sub": r"D:\Work\2026\statements and 9 items",
    "c3_meta": "Files & folders · 55 min ago · 9 items",
    "c4_title": "git rebase -i HEAD~3",
    "c4_sub": "Tidy the last three commits and review before pushing.",
    "c4_meta": "Text · 1 hour ago · 75 chars",
    "yesterday": "Yesterday",
    "yesterday_count": "7 items",
    "earlier": "12/12",
    "earlier_count": "5 items",
    "status": "Image cache 12.4 MB",
    "count": "21 items",
}

# ---------------- 设置 ----------------

SETTINGS_CSS = BASE_CSS + """
  .body { flex: 1; display: flex; min-height: 0; }
  .nav { width: 136px; flex: none; padding: 4px 0 0 10px; }
  .nav .item {
    height: 34px; margin-bottom: 2px; padding: 0 10px; border-radius: 6px;
    display: flex; align-items: center; font-size: 12px; color: #B4B4B4;
  }
  .nav .item.on { background: rgba(96,205,255,0.13); color: #60CDFF; }
  .content { flex: 1; min-width: 0; padding: 4px 14px 18px 12px; }
  .sec { font-size: 12.5px; font-weight: 600; }
  .hint { font-size: 10.5px; color: #8A8A8A; margin: 2px 0 8px; }
  .segs { display: flex; flex-wrap: wrap; margin-bottom: 6px; }
  .seg {
    height: 28px; min-width: 62px; padding: 0 12px; margin: 0 6px 6px 0;
    border: 1px solid rgba(255,255,255,0.12); border-radius: 6px;
    display: flex; align-items: center; justify-content: center; font-size: 12px;
  }
  .seg.on { border-color: #60CDFF; background: rgba(96,205,255,0.13); }
  .divider { height: 1px; background: rgba(255,255,255,0.12); margin: 0 0 12px; }
  .row { display: flex; align-items: center; }
  .row .t { font-size: 12.5px; font-weight: 600; }
  .row .d { font-size: 10.5px; color: #8A8A8A; margin-top: 2px; max-width: 300px; }
  .row .grow { flex: 1; }
  .sw { width: 40px; height: 20px; border-radius: 10px; background: rgba(255,255,255,0.12); position: relative; flex: none; }
  .sw::after { content: ''; position: absolute; left: 3px; top: 3px; width: 14px; height: 14px; border-radius: 50%; background: #fff; }
  .sw.on { background: #60CDFF; }
  .sw.on::after { left: auto; right: 3px; }
  .keys { display: grid; grid-template-columns: 1fr 1fr; gap: 0 6px; margin-bottom: 6px; }
  .keys .seg { margin: 0 0 6px 0; }
  .field { display: flex; align-items: center; font-size: 12px; margin-bottom: 12px; }
  .field .box {
    width: 54px; height: 26px; margin: 0 6px 0 6px; padding: 0 8px;
    background: #2A2A2A; border: 1px solid rgba(255,255,255,0.12); border-radius: 6px;
    display: flex; align-items: center;
  }
  .field .tip { font-size: 10.5px; color: #8A8A8A; margin-left: 4px; }
"""


def settings_shell(t: dict, page: str, content: str) -> str:
    nav = "".join(
        f'<div class="item{" on" if key == page else ""}">{label}</div>'
        for key, label in (("general", t["navGeneral"]), ("behavior", t["navBehavior"]),
                           ("list", t["navList"]), ("cleanup", t["navCleanup"])))
    return f"""
  <div class="win" style="width:560px;height:520px">
    <div class="titlebar">
      <div class="t">{t['title']}</div>
      <div class="actions"><div class="ibtn">{CLOSE_ICON}</div></div>
    </div>
    <div class="body">
      <div class="nav">{nav}</div>
      <div class="content">{content}</div>
    </div>
  </div>
"""


def settings_body(t: dict) -> str:
    content = f"""
        <div class="sec">{t['language']}</div>
        <div class="hint">{t['languageHint']}</div>
        <div class="segs"><div class="seg on">{t['langZh']}</div><div class="seg">{t['langEn']}</div></div>

        <div class="divider"></div>

        <div class="sec">{t['theme']}</div>
        <div class="hint">{t['themeHint']}</div>
        <div class="segs"><div class="seg">{t['themeSystem']}</div><div class="seg">{t['themeLight']}</div><div class="seg on">{t['themeDark']}</div></div>

        <div class="divider"></div>

        <div class="row">
          <div><div class="t">{t['startup']}</div><div class="d">{t['startupHint']}</div></div>
          <div class="grow"></div><div class="sw"></div>
        </div>
    """
    return settings_shell(t, "general", content)


def settings_behavior_body(t: dict) -> str:
    content = f"""
        <div class="sec">{t['hotkey']}</div>
        <div class="hint">{t['hotkeyHint']}</div>
        <div class="keys">
          <div class="seg on">{t['hotkeyAltV']}</div>
          <div class="seg">{t['hotkeyCtrlShiftV']}</div>
          <div class="seg">{t['hotkeyCtrlAltV']}</div>
          <div class="seg">{t['hotkeyWinShiftV']}</div>
        </div>

        <div class="divider"></div>

        <div class="row">
          <div><div class="t">{t['winV']}</div><div class="d">{t['winVHint']}</div></div>
          <div class="grow"></div><div class="sw on"></div>
        </div>
    """
    return settings_shell(t, "behavior", content)


def settings_cleanup_body(t: dict) -> str:
    content = f"""
        <div class="sec">{t['cleanup']}</div>
        <div class="hint">{t['cleanupHint']}</div>

        <div class="field"><span>{t['retention']}</span><span class="box">{t['retentionValue']}</span><span>{t['days']}</span><span class="tip">{t['retentionHint']}</span></div>
        <div class="field"><span>{t['trashRetention']}</span><span class="box">{t['trashRetentionValue']}</span><span>{t['days']}</span><span class="tip">{t['trashRetentionHint']}</span></div>

        <div class="divider"></div>

        <div class="row">
          <div><div class="t">{t['clearOnStartup']}</div><div class="d">{t['clearOnStartupHint']}</div></div>
          <div class="grow"></div><div class="sw"></div>
        </div>
    """
    return settings_shell(t, "cleanup", content)

SETTINGS_ZH = {
    "title": "设置",
    "navGeneral": "常规",
    "navBehavior": "使用方式",
    "navList": "列表",
    "navCleanup": "清理",
    "language": "语言",
    "languageHint": "界面语言，立即生效。",
    "langZh": "中文",
    "langEn": "English",
    "theme": "主题",
    "themeHint": "跟随系统，或强制使用浅色、深色。",
    "themeSystem": "跟随系统",
    "themeLight": "浅色",
    "themeDark": "深色",
    "startup": "开机启动",
    "startupHint": "登录 Windows 后自动在后台运行。",
    "hotkey": "快捷键",
    "hotkeyHint": "打开面板的全局热键。被其他程序占用时会自动换用下一个。",
    "hotkeyAltV": "Alt + V",
    "hotkeyCtrlShiftV": "Ctrl + Shift + V",
    "hotkeyCtrlAltV": "Ctrl + Alt + V",
    "hotkeyWinShiftV": "Win + Shift + V",
    "winV": "接管 Win + V",
    "winVHint": "让系统自带的剪贴板快捷键让位，改为打开 OatClipboard。切换时需要重启一次资源管理器。",
    "cleanup": "历史清理",
    "cleanupHint": "超过保留天数的未置顶条目会自动移入回收站；回收站里超过保留天数的条目会被彻底删除。置顶条目不受影响。",
    "retention": "保留",
    "retentionValue": "30",
    "retentionHint": "0 表示不按时间清理",
    "trashRetention": "回收站保留",
    "trashRetentionValue": "7",
    "trashRetentionHint": "0 表示不自动彻底删除",
    "days": "天",
    "clearOnStartup": "启动时清空历史",
    "clearOnStartupHint": "每次启动把未置顶的条目移入回收站，仍可在回收站恢复。",
}

SETTINGS_EN = {
    "title": "Settings",
    "navGeneral": "General",
    "navBehavior": "Behavior",
    "navList": "List",
    "navCleanup": "Cleanup",
    "language": "Language",
    "languageHint": "Takes effect immediately.",
    "langZh": "中文",
    "langEn": "English",
    "theme": "Theme",
    "themeHint": "Follow the system, or force light or dark.",
    "themeSystem": "System",
    "themeLight": "Light",
    "themeDark": "Dark",
    "startup": "Start with Windows",
    "startupHint": "Run in the background after you sign in.",
    "hotkey": "Shortcut",
    "hotkeyHint": "Global shortcut that opens the panel. If another app owns it, the next one is used.",
    "hotkeyAltV": "Alt + V",
    "hotkeyCtrlShiftV": "Ctrl + Shift + V",
    "hotkeyCtrlAltV": "Ctrl + Alt + V",
    "hotkeyWinShiftV": "Win + Shift + V",
    "winV": "Take over Win + V",
    "winVHint": "Makes the system clipboard shortcut step aside and opens OatClipboard instead. Explorer restarts once.",
    "cleanup": "History cleanup",
    "cleanupHint": "Unpinned entries older than the retention period move to the trash; trash items older than that are deleted for good. Pinned entries are kept.",
    "retention": "Keep",
    "retentionValue": "30",
    "retentionHint": "0 means never clean up by age",
    "trashRetention": "Keep in trash",
    "trashRetentionValue": "7",
    "trashRetentionHint": "0 means never delete automatically",
    "days": "days",
    "clearOnStartup": "Clear history at startup",
    "clearOnStartupHint": "Moves unpinned entries to the trash on every launch; you can still restore them.",
}

# ---------------- 展开文件 ----------------

GALLERY_CSS = BASE_CSS + """
  .grid { flex: 1; padding: 6px 10px 6px 14px; display: flex; flex-wrap: wrap; align-content: flex-start; }
  .tile {
    width: 104px; height: 124px; margin: 0 8px 8px 0;
    border-radius: 8px; background: #383838; border: 1px solid transparent;
    display: flex; flex-direction: column; overflow: hidden;
  }
  .tile.on { border: 1.5px solid #60CDFF; background: rgba(96,205,255,0.10); }
  .tile .img { height: 92px; display: flex; align-items: center; justify-content: center; }
  .tile .ph { width: 62px; height: 48px; border-radius: 4px; overflow: hidden; }
  .tile .glyph { width: 62px; height: 48px; display: flex; align-items: center; justify-content: center; }
  .tile .nm { font-size: 10px; color: #A8A8A8; padding: 6px 6px 4px; height: 32px; display: flex; align-items: center; }
  .status { height: 30px; display: flex; align-items: center; padding: 0 14px; font-size: 10.5px; color: #8A8A8A; flex: none; }
"""


def tile(kind: str, name: str, on: bool = False) -> str:
    body = (f'<div class="ph">{thumb(kind, 62, 48)}</div>' if kind != "folder"
            else f'<div class="glyph">{FOLDER_GLYPH}</div>')
    cls = "tile on" if on else "tile"
    return f'<div class="{cls}"><div class="img">{body}</div><div class="nm">{name}</div></div>'


def gallery_body(t: dict) -> str:
    items = [
        tile("screen", "shot-01.png", True),
        tile("portrait", "avatar.png", True),
        tile("doc", "invoice.xlsx", True),
        tile("doc", "README.md"),
        tile("code", "build.ps1"),
        tile("doc", "notes.txt"),
        tile("photo", "deck.pptx"),
        tile("code", "data.json"),
        tile("folder", "assets"),
    ]

    return f"""
  <div class="win" style="width:470px;height:560px">
    <div class="titlebar">
      <div class="t">{t['title']}</div>
      <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{CLOSE_ICON}</div></div>
    </div>
    <div class="grid">{''.join(items)}</div>
    <div class="status">{t['status']}</div>
  </div>
"""

GALLERY_ZH = {
    "title": "OatClipboard · shot-01.png 等 9 项",
    "status": "已选 3 项",
}

GALLERY_EN = {
    "title": "OatClipboard · shot-01.png and 9 items",
    "status": "3 selected",
}


# ---------------- 主面板外壳（历史 / 回收站 / 月历共用） ----------------

def window_shell(t: dict, *, active: str = "all", list_html: str = "", overlay: str = "") -> str:
    return f"""
  <div class="win" style="width:372px;height:560px">
    <div class="topbar">
      <div class="search">{SEARCH_ICON}<span class="ph">{t['search']}</span></div>
      <div class="top-actions"><div class="ibtn">{GEAR_ICON}</div><div class="ibtn">{BROOM_ICON}</div><div class="ibtn">{CLOSE_ICON}</div></div>
    </div>
    <div class="tabs">{tabs(active)}</div>
    <div class="list">{list_html}</div>
    <div class="statusbar"><span>{t['status']}</span><span class="count">{t['count']}</span></div>
    {overlay}
  </div>
"""


# ---------------- 月历弹窗 ----------------

CALENDAR_CSS = MAIN_CSS + """
  .cal {
    position: absolute; left: 92px; top: 82px; width: 268px; z-index: 6;
    background: #252525; border: 1px solid rgba(255,255,255,0.15);
    border-radius: 10px; padding: 6px 8px 8px;
    box-shadow: 0 12px 28px rgba(0,0,0,0.5);
  }
  .cal-head { display: flex; align-items: center; margin: 0 2px 4px 4px; }
  .cal-head .m { font-size: 12px; font-weight: 600; }
  .cal-head .nav { margin-left: auto; display: flex; }
  .cal-head .nav div { width: 24px; height: 24px; display: flex; align-items: center; justify-content: center; }
  .cal-week { display: grid; grid-template-columns: repeat(7, 1fr); margin-bottom: 2px; }
  .cal-week span { text-align: center; font-size: 10px; color: #8A8A8A; }
  .cal-grid { display: grid; grid-template-columns: repeat(7, 1fr); justify-items: center; }
  .cal-cell {
    width: 34px; height: 36px; margin: 1px 0; border-radius: 7px;
    display: flex; flex-direction: column; align-items: center; justify-content: center;
  }
  .cal-cell .d { font-size: 11.5px; color: #8A8A8A; opacity: 0.55; line-height: 1.2; }
  .cal-cell .c { font-size: 8.5px; color: #60CDFF; line-height: 1.1; }
  .cal-cell.has .d { color: #FFFFFF; opacity: 1; }
  .cal-cell.today { background: #60CDFF; }
  .cal-cell.today .d, .cal-cell.today .c { color: #151515; opacity: 1; }
"""

CAL_YEAR, CAL_MONTH = 2026, 12
CAL_TODAY = dt.date(CAL_YEAR, CAL_MONTH, 14)
CAL_COUNTS = {1: 2, 2: 3, 5: 1, 8: 2, 9: 4, 12: 5, 13: 7, 14: 3}


def calendar_overlay(t: dict) -> str:
    first = dt.date(CAL_YEAR, CAL_MONTH, 1)
    offset = first.weekday()  # 周一起算
    next_first = dt.date(CAL_YEAR + (CAL_MONTH // 12), CAL_MONTH % 12 + 1, 1)
    days = (next_first - first).days
    rows = (offset + days + 6) // 7
    start = first - dt.timedelta(days=offset)

    cells = []
    for index in range(rows * 7):
        day = start + dt.timedelta(days=index)
        count = CAL_COUNTS.get(day.day, 0) if day.month == CAL_MONTH else 0
        cls = "cal-cell"
        if day == CAL_TODAY:
            cls += " today"
        elif count:
            cls += " has"
        count_html = f'<span class="c">{count}</span>' if count else ""
        cells.append(f'<div class="{cls}"><span class="d">{day.day}</span>{count_html}</div>')

    weekdays = "".join(f"<span>{w}</span>" for w in t["weekdays"])
    month_label = t["month"].format(CAL_YEAR, CAL_MONTH)

    return f"""
    <div class="cal">
      <div class="cal-head">
        <div class="m">{month_label}</div>
        <div class="nav">
          <div><svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M14 6 L8 12 L14 18"/></svg></div>
          <div><svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="#B4B4B4" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M10 6 L16 12 L10 18"/></svg></div>
        </div>
      </div>
      <div class="cal-week">{weekdays}</div>
      <div class="cal-grid">{''.join(cells)}</div>
    </div>
    """


CALENDAR_ZH = {"month": "{0}年{1}月", "weekdays": "一 二 三 四 五 六 日".split()}
CALENDAR_EN = {"month": "{0}/{1}", "weekdays": "Mo Tu We Th Fr Sa Su".split()}


def calendar_body(t: dict, main: dict) -> str:
    # 弹窗盖在列表上，背后仍要有真实的历史卡片，否则看起来像"面板是空的"。
    return window_shell(main, list_html=history_cards(main), overlay=calendar_overlay(t))


# ---------------- 回收站 ----------------

def trash_cards(t: dict) -> str:
    def text_card(key: str, selected: bool = False) -> str:
        cls = "card plain sel" if selected else "card plain"
        return f"""
      <div class="{cls}">
        <div class="body">
          <div class="title">{t[key + '_title']}</div>
          <div class="sub">{t[key + '_sub']}</div>
          <div class="meta">{t[key + '_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{MORE_ICON}</div></div>
      </div>"""

    return (text_card("t1") + text_card("t2") + f"""
      <div class="card">
        <div class="thumb"><div class="img">{thumb("photo", 52, 52)}</div></div>
        <div class="body">
          <div class="title">{t['t3_title']}</div>
          <div class="sub">{t['t3_sub']}</div>
          <div class="meta">{t['t3_meta']}</div>
        </div>
        <div class="actions"><div class="ibtn">{MORE_ICON}</div></div>
      </div>""" + text_card("t4", True))


def trash_overlay(t: dict) -> str:
    # 贴着最后一张卡片的"…"往下展开，落在列表下方的空白里，不压住正文。
    return f"""
    <div class="ctx">
      <div class="mi hot">{t['restore']}</div>
      <div class="mi">{t['purge']}</div>
    </div>"""


TRASH_ZH = {
    "search": "搜索历史…",
    "status": "图片缓存 12.4 MB",
    "count": "4 项",
    "t1_title": "上周的会议纪要",
    "t1_sub": "产品例会：确认下周发布，回归测试周四开始。",
    "t1_meta": "文本 · 2 小时前 · 64 字符",
    "t2_title": "git push origin main --force-with-lease",
    "t2_sub": "只在临时分支上用，推之前先看一遍 diff。",
    "t2_meta": "文本 · 5 小时前 · 52 字符",
    "t3_title": "screenshot.png",
    "t3_sub": r"C:\Users\22170\Pictures\Screenshots",
    "t3_meta": "图片 · 昨天 18:42 · 1920×1080",
    "t4_title": "结算表.xlsx",
    "t4_sub": r"D:\Work\2026\结算",
    "t4_meta": "文件 · 12月12日 · 1 项",
    "restore": "恢复",
    "purge": "彻底删除",
}

TRASH_EN = {
    "search": "Search history…",
    "status": "Image cache 12.4 MB",
    "count": "4 items",
    "t1_title": "Meeting notes from last week",
    "t1_sub": "Product sync: release confirmed, regression starts Thursday.",
    "t1_meta": "Text · 2 hours ago · 74 chars",
    "t2_title": "git push origin main --force-with-lease",
    "t2_sub": "Only on throwaway branches; check the diff first.",
    "t2_meta": "Text · 5 hours ago · 61 chars",
    "t3_title": "screenshot.png",
    "t3_sub": r"C:\Users\me\Pictures\Screenshots",
    "t3_meta": "Image · yesterday 18:42 · 1920×1080",
    "t4_title": "statement.xlsx",
    "t4_sub": r"D:\Work\2026\statements",
    "t4_meta": "File · 12/12 · 1 item",
    "restore": "Restore",
    "purge": "Delete permanently",
}


def trash_body(t: dict) -> str:
    return window_shell(t, active="trash", list_html=trash_cards(t), overlay=trash_overlay(t))


# ---------------- 长文本预览 ----------------

TEXT_CSS = BASE_CSS + """
  .text { flex: 1; min-height: 0; padding: 2px 10px 14px 14px; font-size: 12.5px; line-height: 21px; color: #E8E8E8; }
  .text .h { color: #FFFFFF; font-weight: 600; margin-bottom: 8px; }
  .text .p { margin-bottom: 12px; }
  .text .s { color: #FFFFFF; font-weight: 600; margin: 2px 0 4px; }
  .text .li { margin-bottom: 3px; }
"""


def text_body(t: dict) -> str:
    lines = "".join(f'<div class="{cls}">{text}</div>' for cls, text in t["lines"])
    return f"""
  <div class="win" style="width:430px;height:560px">
    <div class="titlebar">
      <div class="t">{t['title']}</div>
      <div class="actions"><div class="ibtn">{PIN_ICON}</div><div class="ibtn">{CLOSE_ICON}</div></div>
    </div>
    <div class="text">{lines}</div>
  </div>
"""


TEXT_ZH = {
    "title": "季度复盘与发布安排",
    "lines": [
        ("p", "周五前完成构建与回归测试；发布前确认搜索、日期分组和备份策略。"),
        ("s", "本周进展"),
        ("li", "• 搜索改到后台线程，输入时不再卡顿"),
        ("li", "• 记录按日期分组，旧日期默认折叠"),
        ("li", "• 右上角月历可以直接跳到有记录的日期"),
        ("s", "待办"),
        ("li", "1. 跑一遍全量回归：verify / incremental / fuzz"),
        ("li", "2. 更新 README 的中英文预览图"),
        ("li", "3. 确认 Win11 与 Win10 上的圆角和对比度"),
        ("s", "备注"),
        ("li", "文本预览支持 Ctrl + 滚轮调整字号；超过 20 万字符会分批渲染。"),
    ],
}

TEXT_EN = {
    "title": "Quarterly review and release plan",
    "lines": [
        ("p", "Finish the build and regression tests by Friday; verify search, day groups and backups before shipping."),
        ("s", "This week"),
        ("li", "• Search moved to a background thread, so typing no longer stutters"),
        ("li", "• Entries are grouped by day and older days stay collapsed"),
        ("li", "• The calendar jumps to any day that has records"),
        ("s", "TODO"),
        ("li", "1. Run the full regression: verify / incremental / fuzz"),
        ("li", "2. Refresh the README previews in both languages"),
        ("li", "3. Check corners and contrast on Win11 and Win10"),
        ("s", "Note"),
        ("li", "Ctrl + wheel changes the font size; text over 200k characters renders in batches."),
    ],
}


def write(name: str, html: str) -> None:
    (OUT / name).write_text(html, encoding="utf-8")


write("main-zh.html", page(MAIN_CSS, main_body(MAIN_ZH), 372, 560))
write("main-en.html", page(MAIN_CSS, main_body(MAIN_EN), 372, 560))
write("calendar-zh.html", page(CALENDAR_CSS, calendar_body(CALENDAR_ZH, MAIN_ZH), 372, 560))
write("calendar-en.html", page(CALENDAR_CSS, calendar_body(CALENDAR_EN, MAIN_EN), 372, 560))
write("trash-zh.html", page(MAIN_CSS, trash_body(TRASH_ZH), 372, 560))
write("trash-en.html", page(MAIN_CSS, trash_body(TRASH_EN), 372, 560))
write("text-zh.html", page(TEXT_CSS, text_body(TEXT_ZH), 430, 560))
write("text-en.html", page(TEXT_CSS, text_body(TEXT_EN), 430, 560))
write("settings-zh.html", page(SETTINGS_CSS, settings_body(SETTINGS_ZH), 560, 520))
write("settings-en.html", page(SETTINGS_CSS, settings_body(SETTINGS_EN), 560, 520))
write("settings-behavior-zh.html", page(SETTINGS_CSS, settings_behavior_body(SETTINGS_ZH), 560, 520))
write("settings-behavior-en.html", page(SETTINGS_CSS, settings_behavior_body(SETTINGS_EN), 560, 520))
write("settings-cleanup-zh.html", page(SETTINGS_CSS, settings_cleanup_body(SETTINGS_ZH), 560, 520))
write("settings-cleanup-en.html", page(SETTINGS_CSS, settings_cleanup_body(SETTINGS_EN), 560, 520))
write("gallery-zh.html", page(GALLERY_CSS, gallery_body(GALLERY_ZH), 470, 560))
write("gallery-en.html", page(GALLERY_CSS, gallery_body(GALLERY_EN), 470, 560))
print("done")

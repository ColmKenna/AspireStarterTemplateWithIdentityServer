#!/usr/bin/env python3
"""Verify WCAG 2.2 Level AA color contrast across web stylesheets.

Parses root custom properties and component selector declarations directly from:
  - src/IdentityServerProject/wwwroot/css/shared.css
  - src/IdentityServerProject/wwwroot/css/admin.css
  - src/IdentityServerProject/wwwroot/css/public.css
# samples:begin
  - src/Sales.Web/wwwroot/css/site.css
  - src/Sales.Spa.Client/src/styles.css
# samples:end

Exits 0 when every audited pair meets WCAG 2.2 Level AA thresholds:
  - SC 1.4.3 (Normal text): >= 4.5:1
  - SC 1.4.11 (Non-text UI boundaries, icons, focus indicators): >= 3.0:1

Exits 1 if any pair falls below its threshold or if an expected token/rule is missing.
Zero external dependencies (Python 3 standard library only).
"""

from __future__ import annotations

import argparse
import re
import sys
from dataclasses import dataclass
from pathlib import Path

HEX_RE = re.compile(r"#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{3})\b")
VAR_RE = re.compile(r"var\(\s*(--[a-zA-Z0-9_-]+)\s*(?:,\s*([^)]+))?\)")
COMMENT_RE = re.compile(r"/\*.*?\*/", re.DOTALL)


def strip_comments(css: str) -> str:
    return COMMENT_RE.sub("", css)


def normalize_selector(selector: str) -> str:
    return re.sub(r"\s+", " ", selector.strip())


def split_selectors(selector_group: str) -> list[str]:
    """Split a CSS selector list on top-level commas (ignoring commas inside parentheses)."""
    parts: list[str] = []
    depth = 0
    start = 0
    for idx, ch in enumerate(selector_group):
        if ch == "(":
            depth += 1
        elif ch == ")" and depth > 0:
            depth -= 1
        elif ch == "," and depth == 0:
            parts.append(selector_group[start:idx])
            start = idx + 1
    parts.append(selector_group[start:])
    return parts


def parse_declarations(body: str) -> dict[str, str]:
    decls: dict[str, str] = {}
    for raw in body.split(";"):
        if ":" not in raw:
            continue
        prop, value = raw.split(":", 1)
        prop = prop.strip().lower()
        value = re.sub(r"\s*!important\s*$", "", value.strip(), flags=re.IGNORECASE)
        if prop:
            decls[prop] = value
    return decls


def parse_css_rules(css_text: str) -> dict[str, dict[str, str]]:
    """Parse top-level CSS rules into a selector -> declarations map."""
    text = strip_comments(css_text)
    rules: dict[str, dict[str, str]] = {}
    i = 0
    n = len(text)

    while i < n:
        # Skip whitespace
        while i < n and text[i].isspace():
            i += 1
        if i >= n:
            break

        # Skip @-rules (e.g. @media, @keyframes) by matching balanced braces
        if text[i] == "@":
            brace = text.find("{", i)
            semi = text.find(";", i)
            if semi != -1 and (brace == -1 or semi < brace):
                i = semi + 1
                continue
            if brace == -1:
                break
            depth = 1
            j = brace + 1
            while j < n and depth > 0:
                if text[j] == "{":
                    depth += 1
                elif text[j] == "}":
                    depth -= 1
                j += 1
            i = j
            continue

        brace = text.find("{", i)
        if brace == -1:
            break
        close = text.find("}", brace + 1)
        if close == -1:
            break

        selector_group = text[i:brace]
        body = text[brace + 1 : close]
        decls = parse_declarations(body)

        for raw_sel in split_selectors(selector_group):
            sel = normalize_selector(raw_sel)
            if not sel:
                continue
            existing = rules.setdefault(sel, {})
            existing.update(decls)

        i = close + 1

    return rules


def parse_root_tokens(rules: dict[str, dict[str, str]]) -> dict[str, str]:
    root = rules.get(":root", {})
    return {k: v for k, v in root.items() if k.startswith("--")}


def resolve_value(value: str, tokens: dict[str, str], _depth: int = 0) -> str:
    if _depth > 16:
        raise ValueError(f"Circular CSS custom property reference in: {value!r}")

    def _replace(match: re.Match[str]) -> str:
        name = match.group(1)
        fallback = match.group(2)
        if name in tokens:
            return resolve_value(tokens[name], tokens, _depth + 1)
        if fallback is not None:
            return resolve_value(fallback.strip(), tokens, _depth + 1)
        raise KeyError(f"Undefined CSS custom property: {name}")

    return VAR_RE.sub(_replace, value).strip()


def extract_hex(value: str, tokens: dict[str, str]) -> str:
    resolved = resolve_value(value, tokens)
    matches = HEX_RE.findall(resolved)
    if not matches:
        raise ValueError(f"Could not extract hex color from {value!r} (resolved: {resolved!r})")
    hex_color = matches[-1].lower()
    if len(hex_color) == 4:
        hex_color = "#" + "".join(ch * 2 for ch in hex_color[1:])
    return hex_color


def relative_luminance(hex_color: str) -> float:
    r = int(hex_color[1:3], 16) / 255.0
    g = int(hex_color[3:5], 16) / 255.0
    b = int(hex_color[5:7], 16) / 255.0

    def linearize(channel: float) -> float:
        return channel / 12.92 if channel <= 0.04045 else ((channel + 0.055) / 1.055) ** 2.4

    return 0.2126 * linearize(r) + 0.7152 * linearize(g) + 0.0722 * linearize(b)


def contrast_ratio(fg_hex: str, bg_hex: str) -> float:
    l1 = relative_luminance(fg_hex)
    l2 = relative_luminance(bg_hex)
    lighter = max(l1, l2)
    darker = min(l1, l2)
    return (lighter + 0.05) / (darker + 0.05)


@dataclass(frozen=True)
class ColorSource:
    """Identifies where to read a CSS color value."""

    sheet: str  # a stylesheet name from locate_stylesheets, or "literal"
    selector: str | None = None
    prop: str | None = None
    token: str | None = None
    literal: str | None = None


@dataclass(frozen=True)
class ContrastCheck:
    name: str
    criterion: str  # "SC 1.4.3" or "SC 1.4.11"
    min_ratio: float
    fg: ColorSource
    bg: ColorSource


def read_color(
    src: ColorSource,
    sheets: dict[str, dict[str, dict[str, str]]],
    tokens_by_sheet: dict[str, dict[str, str]],
) -> str:
    if src.sheet == "literal":
        assert src.literal is not None
        return extract_hex(src.literal, {})

    tokens = tokens_by_sheet[src.sheet]

    if src.token is not None:
        if src.token not in tokens:
            raise KeyError(f"Token {src.token} not found in {src.sheet} :root")
        return extract_hex(tokens[src.token], tokens)

    assert src.selector is not None and src.prop is not None
    rules = sheets[src.sheet]
    sel = normalize_selector(src.selector)
    if sel not in rules:
        raise KeyError(f"Selector {sel!r} not found in {src.sheet}.css")
    decls = rules[sel]
    if src.prop not in decls:
        raise KeyError(f"Property {src.prop!r} not found on {sel!r} in {src.sheet}.css")
    return extract_hex(decls[src.prop], tokens)


def build_checks() -> list[ContrastCheck]:
    def tok(sheet: str, token: str) -> ColorSource:
        return ColorSource(sheet=sheet, token=token)

    def prop(sheet: str, selector: str, prop_name: str) -> ColorSource:
        return ColorSource(sheet=sheet, selector=selector, prop=prop_name)

    def lit(hex_val: str) -> ColorSource:
        return ColorSource(sheet="literal", literal=hex_val)

    return [
        # --- shared.css (6 audited pairs + focus/accent-dark guards) ---
        ContrastCheck("shared: ck-tabs inactive tab text", "SC 1.4.3", 4.5, tok("shared", "--tab-text"), tok("shared", "--tab-bg")),
        ContrastCheck("shared: ck-tabs hovered tab text", "SC 1.4.3", 4.5, tok("shared", "--tab-text"), tok("shared", "--tab-hover-bg")),
        ContrastCheck("shared: ck-tabs active tab text", "SC 1.4.3", 4.5, tok("shared", "--text-light"), tok("shared", "--primary-color")),
        ContrastCheck("shared: ck-tabs active tab label (--tab-active-text on --tab-active-bg)", "SC 1.4.3", 4.5, tok("shared", "--tab-active-text"), tok("shared", "--tab-active-bg")),
        ContrastCheck("shared: ck-tabs active tab hovered label (--tab-active-text on --tab-hover-bg)", "SC 1.4.3", 4.5, tok("shared", "--tab-active-text"), tok("shared", "--tab-hover-bg")),
        ContrastCheck("shared: ck-tabs active tab border (--tab-active-border on --tab-active-bg)", "SC 1.4.11", 3.0, tok("shared", "--tab-active-border"), tok("shared", "--tab-active-bg")),
        ContrastCheck("shared: ck-tabs active tab focus outline (--focus-color on --tab-active-bg)", "SC 1.4.11", 3.0, tok("shared", "--focus-color"), tok("shared", "--tab-active-bg")),
        ContrastCheck("shared: ck-tabs fallback --text-light on --primary-hover", "SC 1.4.3", 4.5, tok("shared", "--text-light"), tok("shared", "--primary-hover")),
        ContrastCheck("shared: .brand-icon text on --accent", "SC 1.4.3", 4.5, prop("shared", ".brand-icon", "color"), prop("shared", ".brand-icon", "background")),
        ContrastCheck("shared: .btn-secondary border", "SC 1.4.11", 3.0, prop("shared", ".btn-secondary", "border"), prop("shared", ".btn-secondary", "background")),
        ContrastCheck("shared: .form-control border", "SC 1.4.11", 3.0, prop("shared", ".form-control", "border"), prop("shared", ".form-control", "background-color")),
        ContrastCheck("shared: .form-control:focus-visible outline", "SC 1.4.11", 3.0, prop("shared", ".form-control:focus-visible", "outline"), tok("shared", "--bg")),
        ContrastCheck("shared: --focus-color on --bg", "SC 1.4.11", 3.0, tok("shared", "--focus-color"), tok("shared", "--bg")),
        ContrastCheck("shared: white text on --accent-dark", "SC 1.4.3", 4.5, lit("#ffffff"), tok("shared", "--accent-dark")),
        # --- public.css (2 audited pairs + field-icon) ---
        ContrastCheck("public: .auth-brand-sub text", "SC 1.4.3", 4.5, prop("public", ".auth-brand-sub", "color"), tok("shared", "--bg")),
        ContrastCheck("public: .auth-footer-text text", "SC 1.4.3", 4.5, prop("public", ".auth-footer-text", "color"), tok("shared", "--bg")),
        ContrastCheck("public: .input-with-icon .field-icon", "SC 1.4.11", 3.0, prop("public", ".input-with-icon .field-icon", "color"), tok("shared", "--bg")),
        # --- admin.css dark sidebar (text + active indicators) ---
        ContrastCheck("admin: .brand-text .brand-sub on dark sidebar", "SC 1.4.3", 4.5, prop("admin", ".brand-text .brand-sub", "color"), tok("shared", "--panel")),
        ContrastCheck("admin: .section-label on dark sidebar", "SC 1.4.3", 4.5, prop("admin", ".section-label", "color"), tok("shared", "--panel")),
        ContrastCheck("admin: .nav-item.active border-left on dark sidebar", "SC 1.4.11", 3.0, prop("admin", ".nav-item.active", "border-left-color"), prop("admin", ".nav-item.active", "background")),
        ContrastCheck("admin: .nav-item.active .item-icon stroke on dark sidebar", "SC 1.4.11", 3.0, prop("admin", ".nav-item.active .item-icon", "stroke"), prop("admin", ".nav-item.active", "background")),
        # --- admin.css light surface text, badges, alerts, and control borders ---
        ContrastCheck("admin: .responsive-table th text", "SC 1.4.3", 4.5, prop("admin", ".responsive-table th", "color"), prop("admin", ".responsive-table th", "background")),
        ContrastCheck("admin: .empty-state text", "SC 1.4.3", 4.5, prop("admin", ".empty-state", "color"), tok("shared", "--bg")),
        ContrastCheck("admin: .field-label text", "SC 1.4.3", 4.5, prop("admin", ".field-label", "color"), tok("shared", "--bg")),
        ContrastCheck("shared: .form-text text", "SC 1.4.3", 4.5, prop("shared", ".form-text", "color"), tok("shared", "--bg")),
        ContrastCheck("admin: .btn-tertiary text", "SC 1.4.3", 4.5, prop("admin", ".btn-tertiary", "color"), tok("shared", "--bg")),
        ContrastCheck("admin: .badge-reserved text", "SC 1.4.3", 4.5, prop("admin", ".badge-reserved", "color"), prop("admin", ".badge-reserved", "background")),
        ContrastCheck("admin: .badge-reserved border on --bg", "SC 1.4.11", 3.0, prop("admin", ".badge-reserved", "border"), tok("shared", "--bg")),
        ContrastCheck("admin: .badge-reserved border on --danger-soft", "SC 1.4.11", 3.0, prop("admin", ".badge-reserved", "border"), prop("admin", ".badge-reserved", "background")),
        ContrastCheck("admin: button.badge-reserved:hover border on --bg", "SC 1.4.11", 3.0, prop("admin", "button.badge-reserved:hover", "border-color"), tok("shared", "--bg")),
        ContrastCheck("admin: button.badge-reserved:focus-visible border on --bg", "SC 1.4.11", 3.0, prop("admin", "button.badge-reserved:focus-visible", "border-color"), tok("shared", "--bg")),
        ContrastCheck("admin: .badge-success text", "SC 1.4.3", 4.5, prop("admin", ".badge-success", "color"), prop("admin", ".badge-success", "background")),
        ContrastCheck("admin: .badge-primary text", "SC 1.4.3", 4.5, prop("admin", ".badge-primary", "color"), prop("admin", ".badge-primary", "background")),
        ContrastCheck("admin: .card-badge text", "SC 1.4.3", 4.5, prop("admin", ".card-badge", "color"), prop("admin", ".card-badge", "background")),
        ContrastCheck("admin: .btn-login text", "SC 1.4.3", 4.5, prop("admin", ".btn-login", "color"), prop("admin", ".btn-login", "background")),
        ContrastCheck("admin: .btn-login:hover text", "SC 1.4.3", 4.5, prop("admin", ".btn-login:hover", "color"), prop("admin", ".btn-login:hover", "background")),
        ContrastCheck("admin: .alert-danger text", "SC 1.4.3", 4.5, prop("admin", ".alert-danger", "color"), prop("admin", ".alert-danger", "background")),
        ContrastCheck("admin: .dropdown .logout:hover text", "SC 1.4.3", 4.5, prop("admin", ".dropdown .logout:hover", "color"), prop("admin", ".dropdown .logout:hover", "background")),
        ContrastCheck("admin: .preset-card.active .preset-desc text", "SC 1.4.3", 4.5, prop("admin", ".preset-card.active .preset-desc", "color"), prop("admin", ".preset-card.active", "background")),
        ContrastCheck("admin: locked .scope-chip text", "SC 1.4.3", 4.5, prop("admin", '.scope-chip-container[data-claim-locked="true"] .scope-chip', "color"), prop("admin", ".scope-chip-container", "background")),
        ContrastCheck("admin: .scope-chip-lock icon color", "SC 1.4.11", 3.0, prop("admin", ".scope-chip-lock", "color"), prop("admin", ".scope-chip-container", "background")),
        ContrastCheck("admin: .scope-chip-lock:hover icon color", "SC 1.4.11", 3.0, prop("admin", ".scope-chip-lock:hover", "color"), prop("admin", ".scope-chip-container", "background")),
        ContrastCheck("admin: .scope-chip-lock:focus-visible icon color", "SC 1.4.11", 3.0, prop("admin", ".scope-chip-lock:focus-visible", "color"), prop("admin", ".scope-chip-container", "background")),
        ContrastCheck("admin: .pagination-btn border", "SC 1.4.11", 3.0, prop("admin", ".pagination-btn", "border"), tok("shared", "--bg")),
        ContrastCheck("admin: .btn-danger-outline border", "SC 1.4.11", 3.0, prop("admin", ".btn-danger-outline", "border"), prop("admin", ".btn-danger-outline", "background")),
        ContrastCheck("admin: .scope-checkbox border", "SC 1.4.11", 3.0, prop("admin", ".scope-checkbox", "border"), tok("shared", "--bg")),
        ContrastCheck("admin: .skip-link:focus-visible outline on --bg", "SC 1.4.11", 3.0, prop("admin", ".skip-link:focus-visible", "outline"), tok("shared", "--bg")),
        ContrastCheck("admin: .skip-link:focus-visible box-shadow halo on --panel", "SC 1.4.11", 3.0, prop("admin", ".skip-link:focus-visible", "box-shadow"), tok("shared", "--panel")),
        ContrastCheck("admin: .preset-card border", "SC 1.4.11", 3.0, prop("admin", ".preset-card", "border"), prop("admin", ".preset-card", "background")),
        ContrastCheck("admin: .dashboard-card border", "SC 1.4.11", 3.0, prop("admin", ".dashboard-card", "border"), prop("admin", ".dashboard-card", "background")),
        ContrastCheck("admin: .dashboard-card:hover border", "SC 1.4.11", 3.0, prop("admin", ".dashboard-card:hover", "border-color"), prop("admin", ".dashboard-card", "background")),
        ContrastCheck("admin: .dashboard-card:focus-visible border", "SC 1.4.11", 3.0, prop("admin", ".dashboard-card:focus-visible", "border-color"), prop("admin", ".dashboard-card", "background")),
        ContrastCheck("admin: .dashboard-card-arrow stroke", "SC 1.4.11", 3.0, prop("admin", ".dashboard-card-arrow", "stroke"), prop("admin", ".dashboard-card", "background")),
        ContrastCheck("admin: .dashboard-card--warning border", "SC 1.4.11", 3.0, prop("admin", ".dashboard-card--warning", "border-color"), prop("admin", ".dashboard-card", "background")),
        ContrastCheck("admin: .dashboard-card--warning:hover border", "SC 1.4.11", 3.0, prop("admin", ".dashboard-card--warning:hover", "border-color"), prop("admin", ".dashboard-card", "background")),
        # samples:begin
        # --- Sales.Web site.css (control borders, focus-visible, disabled button) ---
        ContrastCheck("sales_web: --border-control on --surface", "SC 1.4.11", 3.0, tok("sales_web", "--border-control"), tok("sales_web", "--surface")),
        ContrastCheck("sales_web: --border-control on --bg", "SC 1.4.11", 3.0, tok("sales_web", "--border-control"), tok("sales_web", "--bg")),
        ContrastCheck("sales_web: .field input border", "SC 1.4.11", 3.0, prop("sales_web", ".field input", "border"), tok("sales_web", "--surface")),
        ContrastCheck("sales_web: .field select border", "SC 1.4.11", 3.0, prop("sales_web", ".field select", "border"), tok("sales_web", "--surface")),
        ContrastCheck("sales_web: .btn-secondary border", "SC 1.4.11", 3.0, prop("sales_web", ".btn-secondary", "border-color"), prop("sales_web", ".btn-secondary", "background")),
        ContrastCheck("sales_web: global :focus-visible outline on --surface", "SC 1.4.11", 3.0, prop("sales_web", ':where(a, button, input, select, textarea, summary, [tabindex]:not([tabindex="-1"])):focus-visible', "outline"), tok("sales_web", "--surface")),
        ContrastCheck("sales_web: global :focus-visible outline on --bg", "SC 1.4.11", 3.0, prop("sales_web", ':where(a, button, input, select, textarea, summary, [tabindex]:not([tabindex="-1"])):focus-visible', "outline"), tok("sales_web", "--bg")),
        ContrastCheck("sales_web: .btn:disabled text", "SC 1.4.3", 4.5, prop("sales_web", ".btn:disabled", "color"), prop("sales_web", ".btn:disabled", "background")),
        ContrastCheck("sales_web: .btn:disabled border", "SC 1.4.11", 3.0, prop("sales_web", ".btn:disabled", "border-color"), prop("sales_web", ".btn:disabled", "background")),
        # --- Sales.Spa.Client styles.css (control borders, focus-visible, disabled button) ---
        ContrastCheck("sales_spa: --border-control on --surface", "SC 1.4.11", 3.0, tok("sales_spa", "--border-control"), tok("sales_spa", "--surface")),
        ContrastCheck("sales_spa: --border-control on --bg", "SC 1.4.11", 3.0, tok("sales_spa", "--border-control"), tok("sales_spa", "--bg")),
        ContrastCheck("sales_spa: .field input border", "SC 1.4.11", 3.0, prop("sales_spa", ".field input", "border"), tok("sales_spa", "--surface")),
        ContrastCheck("sales_spa: .field select border", "SC 1.4.11", 3.0, prop("sales_spa", ".field select", "border"), tok("sales_spa", "--surface")),
        ContrastCheck("sales_spa: .btn-secondary border", "SC 1.4.11", 3.0, prop("sales_spa", ".btn-secondary", "border-color"), prop("sales_spa", ".btn-secondary", "background")),
        ContrastCheck("sales_spa: global :focus-visible outline on --surface", "SC 1.4.11", 3.0, prop("sales_spa", ':where(a, button, input, select, textarea, summary, [tabindex]:not([tabindex="-1"])):focus-visible', "outline"), tok("sales_spa", "--surface")),
        ContrastCheck("sales_spa: global :focus-visible outline on --bg", "SC 1.4.11", 3.0, prop("sales_spa", ':where(a, button, input, select, textarea, summary, [tabindex]:not([tabindex="-1"])):focus-visible', "outline"), tok("sales_spa", "--bg")),
        ContrastCheck("sales_spa: .btn:disabled text", "SC 1.4.3", 4.5, prop("sales_spa", ".btn:disabled", "color"), prop("sales_spa", ".btn:disabled", "background")),
        ContrastCheck("sales_spa: .btn:disabled border", "SC 1.4.11", 3.0, prop("sales_spa", ".btn:disabled", "border-color"), prop("sales_spa", ".btn:disabled", "background")),
        # samples:end
    ]


def locate_stylesheets(repo_root: Path) -> dict[str, Path]:
    default_web_dir = repo_root / "src" / "IdentityServerProject" / "wwwroot" / "css"

    if (default_web_dir / "shared.css").is_file():
        web_dir = default_web_dir
    else:
        matches = sorted(repo_root.glob("src/*/wwwroot/css/shared.css"))
        if not matches:
            raise FileNotFoundError(f"Could not locate shared.css under {repo_root / 'src'}")
        web_dir = matches[0].parent

    # samples:begin
    sales_web_css = repo_root / "src" / "Sales.Web" / "wwwroot" / "css" / "site.css"
    if not sales_web_css.is_file():
        matches = sorted(repo_root.glob("src/*/wwwroot/css/site.css"))
        if not matches:
            raise FileNotFoundError(f"Could not locate site.css under {repo_root / 'src'}")
        sales_web_css = matches[0]

    sales_spa_css = repo_root / "src" / "Sales.Spa.Client" / "src" / "styles.css"
    if not sales_spa_css.is_file():
        matches = sorted(repo_root.glob("src/*/src/styles.css"))
        if not matches:
            raise FileNotFoundError(f"Could not locate styles.css under {repo_root / 'src'}")
        sales_spa_css = matches[0]
    # samples:end

    return {
        "shared": web_dir / "shared.css",
        "admin": web_dir / "admin.css",
        "public": web_dir / "public.css",
        # samples:begin
        "sales_web": sales_web_css,
        "sales_spa": sales_spa_css,
        # samples:end
    }


def main() -> int:
    parser = argparse.ArgumentParser(description="Verify WCAG 2.2 Level AA CSS color contrast.")
    parser.add_argument(
        "--repo-root",
        type=Path,
        default=Path(__file__).resolve().parents[2],
        help="Path to the repository root (defaults to the repo containing this script).",
    )
    args = parser.parse_args()

    paths = locate_stylesheets(args.repo_root)
    sheets = {name: parse_css_rules(path.read_text(encoding="utf-8")) for name, path in paths.items()}
    web_tokens = parse_root_tokens(sheets["shared"])
    tokens_by_sheet = {
        "shared": web_tokens,
        "admin": web_tokens,
        "public": web_tokens,
        # samples:begin
        "sales_web": parse_root_tokens(sheets["sales_web"]),
        "sales_spa": parse_root_tokens(sheets["sales_spa"]),
        # samples:end
    }

    failures: list[str] = []

    # Guard: locked .scope-chip must not lower contrast via opacity
    locked_chip_sel = '.scope-chip-container[data-claim-locked="true"] .scope-chip'
    locked_chip_decls = sheets["admin"].get(locked_chip_sel, {})
    if "opacity" in locked_chip_decls:
        failures.append(f"FAIL  {locked_chip_sel} still sets opacity: {locked_chip_decls['opacity']}")

    # Guard: decorative --border token remains #e6e8eb
    border_hex = extract_hex(web_tokens["--border"], web_tokens)
    if border_hex != "#e6e8eb":
        failures.append(f"FAIL  shared.css --border changed from #e6e8eb to {border_hex}")

    checks = build_checks()
    for check in checks:
        try:
            fg_hex = read_color(check.fg, sheets, tokens_by_sheet)
            bg_hex = read_color(check.bg, sheets, tokens_by_sheet)
        except (KeyError, ValueError) as exc:
            msg = f"ERROR {check.name}: {exc}"
            print(msg)
            failures.append(msg)
            continue

        ratio = contrast_ratio(fg_hex, bg_hex)
        passed = ratio >= check.min_ratio
        status = "PASS" if passed else "FAIL"
        line = (
            f"{status:<5} [{check.criterion:<9}] {ratio:5.2f}:1 (min {check.min_ratio:.1f}:1) "
            f"{fg_hex} on {bg_hex}  {check.name}"
        )
        print(line)
        if not passed:
            failures.append(line)

    print(f"\nChecked {len(checks)} contrast pairs: {len(checks) - len(failures)} passed, {len(failures)} failed.")
    if failures:
        print("\nContrast verification failed:", file=sys.stderr)
        for failure in failures:
            print(f"  {failure}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

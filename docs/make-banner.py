"""Draws the README banner: a treemap whose highlighted files spell HEFT.

Run once; the results are images/banner-light.svg and images/banner-dark.svg.
Colours, shading and dimming are the app's own (Heft/UI/Theme.cs, Heft/UI/Treemap.cs).
"""
import random
from pathlib import Path

W, H = 1280, 360
TAGLINE = "See what’s filling your drive."
#          Video     Archive   Image     Audio     Document  Code      App       Data
THEMES = {
    "light": dict(fill="257de0 f47230 00b894 f2a600 ee7fac 008a17 6a4ce2 ec4647", panel="ffffff", ink="17191d"),
    "dark": dict(fill="338ced e76624 00a888 d28e05 e24d8b 0aac23 9887ef eb6263", panel="1c1f24", ink="eceef1"),
}

# Letters are 216 high with 76 wide strokes, as rectangles inside a 0-based box.
S, TALL, TOP, LEFT, GAP = 76, 216, 40, 98, 28
LETTERS = [  # (category, width, strokes, holes)
    (0, 268, [(0, 0, S, TALL), (192, 0, S, TALL), (S, 73, 116, 70)], [(S, 0, 116, 73), (S, 143, 116, 73)]),
    (1, 232, [(0, 0, S, TALL), (S, 0, 156, 58), (S, 79, 136, 58), (S, 158, 156, 58)],
     [(S, 58, 156, 21), (S, 137, 156, 21), (212, 79, 20, 58)]),
    (2, 232, [(0, 0, S, TALL), (S, 0, 156, 62), (S, 88, 132, 58)],
     [(S, 62, 156, 26), (208, 88, 24, 58), (S, 146, 156, 70)]),
    (3, 268, [(0, 0, 268, 66), (96, 66, S, 150)], [(0, 66, 96, 150), (172, 66, 96, 150)]),
]


def squarify(sizes, x, y, w, h):
    """The app's layout: rows along the short side, each stopped when its tiles would get thinner."""
    sizes = sorted(sizes, reverse=True)
    scale = w * h / sum(sizes)
    areas, i = [s * scale for s in sizes], 0
    while i < len(areas):
        side, total, best, end = min(w, h), 0, float("inf"), i
        while end < len(areas):
            a, s = areas[end], total + areas[end]
            worst = max(side * side * areas[i] / (s * s), s * s / (side * side * a))
            if worst > best:
                break
            best, total, end = worst, s, end + 1
        thick, along = total / side, 0
        for a in areas[i:end]:
            n = a / thick
            yield (x, y + along, thick, n) if w >= h else (x + along, y, n, thick)
            along += n
        if w >= h:
            x, w = x + thick, w - thick
        else:
            y, h = y + thick, h - thick
        i = end


def split(rng, box, area, spread):
    n = max(1, round(box[2] * box[3] / area))
    return squarify([rng.lognormvariate(0, spread) for _ in range(n)], *box)


def rect(box, cat):
    l, t = round(box[0]), round(box[1])
    r, b = round(box[0] + box[2]) - 1, round(box[1] + box[3]) - 1
    return f'<rect x="{l}" y="{t}" width="{r - l}" height="{b - t}" fill="url(#c{cat})"/>' if r > l and b > t else ""


def draw(theme):
    rng = random.Random(11)
    word_w = sum(l[1] for l in LETTERS) + GAP * (len(LETTERS) - 1)
    right, low = LEFT + word_w, TOP + TALL
    rest = [(0, 0, W, TOP), (0, TOP, LEFT, H - TOP), (right, TOP, W - right, H - TOP),
            (LEFT + 470, low, word_w - 470, H - low), (LEFT, H - 30, 470, 30)]
    lit, x = [], LEFT
    for i, (cat, w, strokes, holes) in enumerate(LETTERS):
        for a, b, c, d in strokes:
            for tile in split(rng, (x + a, TOP + b, c, d), 1150, 0.95):
                lit.append(rect(tile, cat))
        rest += [(x + a, TOP + b, c, d) for a, b, c, d in holes]
        x += w
        if i < len(LETTERS) - 1:
            rest.append((x, TOP, GAP, TALL))
        x += GAP

    dim = []
    for region in rest:
        for folder in split(rng, region, 5200, 0.8):
            cat = rng.choices(range(8), [5, 3, 5, 3, 2, 2, 2, 4])[0]
            for tile in split(rng, folder, rng.choice([110, 260, 700, 2600]), 0.7):
                dim.append(rect(tile, cat if rng.random() < 0.88 else rng.randrange(8)))

    fills = theme["fill"].split()
    shade = lambda c: "".join(f"{round(int(c[i:i + 2], 16) * 0.84):02x}" for i in (0, 2, 4))
    grads = "".join(f'<linearGradient id="c{i}" x2="0" y2="1"><stop stop-color="#{c}"/>'
                    f'<stop offset="1" stop-color="#{shade(c)}"/></linearGradient>' for i, c in enumerate(fills))
    p = theme["panel"]
    # The veil is the app's dimming. It sweeps in once, and rests in place where animation is off.
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" width="{W}" height="{H}" role="img" aria-label="Heft. {TAGLINE}">
<style>
@media (prefers-reduced-motion: no-preference) {{
.veil {{ animation: sweep 1.8s cubic-bezier(.6,0,.2,1) .7s backwards }}
.line {{ animation: show .6s ease-out 2s backwards }}
}}
@keyframes sweep {{ from {{ transform: translateX(-{W + 300}px) }} }}
@keyframes show {{ from {{ opacity: 0 }} }}
</style>
<defs>{grads}<linearGradient id="v"><stop offset="{W / (W + 300):.4f}" stop-color="#{p}" stop-opacity=".86"/><stop offset="1" stop-color="#{p}" stop-opacity="0"/></linearGradient>
<clipPath id="r"><rect width="{W}" height="{H}" rx="14"/></clipPath></defs>
<g clip-path="url(#r)"><rect width="{W}" height="{H}" fill="#{p}"/>
<g shape-rendering="crispEdges">{"".join(dim)}</g>
<rect class="veil" width="{W + 300}" height="{H}" fill="url(#v)"/>
<g shape-rendering="crispEdges">{"".join(lit)}</g>
<text class="line" x="{LEFT}" y="{low + 49}" font-family="'Segoe UI Variable Display','Segoe UI',system-ui,-apple-system,'Helvetica Neue',Arial,sans-serif" font-size="32" font-weight="600" fill="#{theme["ink"]}">{TAGLINE}</text>
</g></svg>
'''


for name, theme in THEMES.items():
    (Path(__file__).parent / "images" / f"banner-{name}.svg").write_text(draw(theme), encoding="utf-8", newline="\n")

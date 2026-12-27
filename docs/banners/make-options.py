"""Draws the banner options beside this script. Three are minimalist, three are 90s fleece."""
import random
from pathlib import Path

W, H = 1280, 360
OUT = Path(__file__).parent
TAG = "See what’s filling your drive."
SANS = "font-family=\"'Segoe UI Variable Display','Segoe UI',system-ui,-apple-system,'Helvetica Neue',Arial,sans-serif\""
OAT, NAVY, TEAL, PINK, PURPLE, MANGO, COBALT = "#eadfc8", "#1d2756", "#00969b", "#d42a78", "#5f3aa6", "#f59b23", "#2358c9"


def save(name, body, defs=""):
    (OUT / f"{name}.svg").write_text(
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" width="{W}" height="{H}" role="img" aria-label="Heft. {TAG}">\n'
        f'<defs>{defs}<clipPath id="card"><rect width="{W}" height="{H}" rx="14"/></clipPath></defs>\n'
        f'<g clip-path="url(#card)">{body}</g></svg>\n', encoding="utf-8", newline="\n")


def rect(x, y, w, h, fill, more=""):
    return f'<rect x="{x:g}" y="{y:g}" width="{w:g}" height="{h:g}" fill="{fill}" {more}/>'


def text(x, y, size, fill, s, weight=600, more=""):
    return f'<text x="{x}" y="{y}" {SANS} font-size="{size}" font-weight="{weight}" fill="{fill}" {more}>{s}</text>'


# ---- letters as right-angled outlines, clockwise from the top left

def letter(c, x, y, w, h, s, a):
    """s is the upright's width, a is the arm's height."""
    m, r, b = y + (h - a) / 2, x + w, y + h
    if c == "H":
        p = [(x, y), (x + s, y), (x + s, m), (r - s, m), (r - s, y), (r, y), (r, b), (r - s, b), (r - s, m + a), (x + s, m + a), (x + s, b), (x, b)]
    elif c == "E":
        p = [(x, y), (r, y), (r, y + a), (x + s, y + a), (x + s, m), (r - w * .08, m), (r - w * .08, m + a), (x + s, m + a), (x + s, b - a), (r, b - a), (r, b), (x, b)]
    elif c == "F":
        m += h * .03
        p = [(x, y), (r, y), (r, y + a), (x + s, y + a), (x + s, m), (r - w * .1, m), (r - w * .1, m + a), (x + s, m + a), (x + s, b), (x, b)]
    else:
        k = x + (w - s) / 2
        p = [(x, y), (r, y), (r, y + a), (k + s, y + a), (k + s, b), (k, b), (k, y + a), (x, y + a)]
    return p


def inset(p, d):
    out = []
    for i, (x, y) in enumerate(p):
        px, py = p[i - 1]
        nx, ny = p[(i + 1) % len(p)]
        dx = dy = 0
        for ax, ay in ((x - px, y - py), (nx - x, ny - y)):  # inward is to the right of travel
            if ax: dy = d if ax > 0 else -d
            else: dx = -d if ay > 0 else d
        out.append((x + dx, y + dy))
    return out


def path(p):
    return "M" + "L".join(f"{x:g} {y:g}" for x, y in p) + "Z"


def word(x, y, h, widths, s, a, gap):
    out = []
    for c, w in zip("HEFT", widths):
        out.append(letter(c, x, y, w, h, s, a))
        x += w + gap
    return out


# ---- minimalist

def weight(ink, paper):
    """Each letter carries more than the last."""
    b, x = rect(0, 0, W, H, paper), 96
    for c, w, s in zip("HEFT", (170, 176, 214, 330), (5, 22, 58, 132)):
        b += f'<path d="{path(letter(c, x, 72, w, 216, s, min(s, 58) if c in "EF" else min(s, 96)))}" fill="{ink}"/>'
        x += w + 66
    return b


def bar(ink, soft, paper, track, fills):
    """A small name and one drive, two-thirds full."""
    b = rect(0, 0, W, H, paper) + text(92, 176, 92, ink, "Heft", 700, 'letter-spacing="-3"')
    b += text(1188, 174, 27, soft, TAG, 400, 'text-anchor="end"')
    b += rect(96, 226, 1092, 44, track)
    x = 96
    for w, f in zip((300, 178, 112, 66, 34), fills):
        b += rect(x, 226, w - 3, 44, f)
        x += w
    return b


def stijl(paper, line, red, blue, yellow):
    """The word's own strokes run on to become the painting's lines."""
    T, L = 24, 8
    top, bot = 74, 286
    mid = 168
    b = rect(0, 0, W, H, paper)
    # planes
    b += rect(0, 0, 96, top, yellow) + rect(120, mid + T, 146, H - mid - T, blue) + rect(720, mid + T, 170, H - mid - T, yellow)
    b += rect(1140, 0, W - 1140, bot - 16, red) + rect(418, bot, 182, H - bot, red) + rect(600, 0, 96, top, blue)
    # running lines
    for x in (96, 266, 394, 696, 1028):
        b += rect(x + (T - L) / 2, 0, L, H, line)
    b += rect(0, top + 8, W, L, line) + rect(0, bot - 16, W, L, line)
    # letters
    b += rect(96, top, T, bot - top, line) + rect(266, top, T, bot - top, line) + rect(96, mid, 194, T, line)
    b += rect(394, top, T, bot - top, line) + "".join(rect(394, y, w, T, line) for y, w in ((top, 206), (mid, 180), (bot - T, 206)))
    b += rect(696, top, T, bot - top, line) + rect(696, top, 194, T, line) + rect(696, mid, 160, T, line)
    b += rect(1028, top, T, bot - top, line) + rect(940, top, 200, T, line)
    return b


# ---- fleece

def pile(name, freq, depth, seed, fuzz):
    """Lights a noise field so that a flat colour looks like brushed pile, with a woolly edge."""
    return (f'<filter id="{name}" x="-3%" y="-3%" width="106%" height="106%" color-interpolation-filters="sRGB">'
            f'<feTurbulence type="fractalNoise" baseFrequency="{freq}" numOctaves="3" seed="{seed}" result="n"/>'
            f'<feColorMatrix in="n" values="0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 1 0 0 0 0" result="a"/>'
            f'<feDiffuseLighting in="a" surfaceScale="{depth}" diffuseConstant="1.42" lighting-color="#fff" result="h"><feDistantLight azimuth="235" elevation="48"/></feDiffuseLighting>'
            # soft shadows: pile never goes black between the tufts
            f'<feComponentTransfer in="h" result="l"><feFuncR type="linear" slope=".52" intercept=".47"/><feFuncG type="linear" slope=".56" intercept=".43"/><feFuncB type="linear" slope=".5" intercept=".49"/></feComponentTransfer>'
            f'<feDisplacementMap in="SourceGraphic" in2="n" scale="{fuzz}" xChannelSelector="R" yChannelSelector="G" result="s"/>'
            f'<feBlend in="s" in2="l" mode="multiply" result="m"/><feComposite in="m" in2="s" operator="in"/></filter>')


SOFT = '<filter id="lift" x="-10%" y="-10%" width="120%" height="125%"><feDropShadow dx="0" dy="4" stdDeviation="4" flood-color="#0b1030" flood-opacity=".45"/></filter>'
WEAVE = ('<pattern id="weave" width="4" height="4" patternUnits="userSpaceOnUse"><path d="M0 0H4M0 2H4" stroke="#fff" stroke-opacity=".10"/>'
         '<path d="M0 0V4M2 0V4" stroke="#000" stroke-opacity=".10"/></pattern>')


def stitch(d, color, width=3, dash="10 7"):
    return f'<path d="{d}" fill="none" stroke="{color}" stroke-width="{width}" stroke-dasharray="{dash}" stroke-linecap="round"/>'


def nylon(d, color):
    return f'<g filter="url(#lift)"><path d="{d}" fill="{color}"/></g><path d="{d}" fill="url(#weave)"/>'


def teeth(x, y0, y1, color="#f4efe2"):
    b, y, i = "", y0, 0
    while y < y1:
        b += rect(x - 9 if i % 2 else x - 1, y, 10, 5, color, 'rx="1.5"')
        y, i = y + 6, i + 1
    return b


def box(x, y, w, h):
    return f"M{x} {y}h{w}v{h}h{-w}Z"


def vest():
    """The chest of an oatmeal vest: teal yoke, zip, contrast pocket."""
    b = f'<g filter="url(#pile)">{rect(-20, -20, W + 40, H + 40, OAT)}</g>'
    letters = word(76, 82, 196, (182, 160, 160, 182), 58, 48, 20)
    b += '<g filter="url(#lift)"><g filter="url(#short)">' + "".join(f'<path d="{path(p)}" fill="{c}"/>' for p, c in zip(letters, (NAVY, PINK, TEAL, PURPLE))) + "</g></g>"
    b += "".join(stitch(path(inset(p, 9)), OAT, 2.6, "8 6") for p in letters)
    # zip
    b += nylon(box(868, 0, 64, H), TEAL) + stitch(f"M877 0V{H}M923 0V{H}", "#bfeceb", 2.4, "8 6")
    b += rect(886, 0, 28, H, NAVY) + teeth(900, 0, H)
    b += f'<g filter="url(#lift)">{rect(884, 86, 32, 40, "#c9ced8", "rx=\"7\"")}{rect(893, 116, 14, 30, "#aab1bf", "rx=\"5\"")}<path d="M900 140v74" stroke="{PINK}" stroke-width="9" stroke-linecap="round"/>{rect(891, 196, 18, 40, PINK, "rx=\"8\"")}</g>'
    # pocket
    b += nylon("M988 92h224v178q0 12 -12 12h-200q-12 0 -12 -12Z", PURPLE)
    b += stitch("M998 160V262q0 10 10 10h184q10 0 10 -10V160", "#d9c9ff", 2.4, "8 6")
    b += nylon("M980 84h240v58l-120 30l-120 -30Z", PINK) + stitch("M990 94h220v41l-110 27l-110 -27Z", "#ffd0e4", 2.4, "8 6")
    b += f'<g filter="url(#lift)"><circle cx="1100" cy="142" r="12" fill="{MANGO}"/></g><circle cx="1100" cy="142" r="6" fill="none" stroke="#a85f06" stroke-width="2"/>'
    save("fleece-vest", b, pile("pile", .075, 7, 4, 0) + pile("short", .2, 2.6, 9, 5) + SOFT + WEAVE)


def blocks():
    """Loud panels sewn together on the diagonal."""
    cuts = [(-60, -60), (300, 180), (600, 480), (830, 710), (1090, 970), (1400, 1400)]
    b = '<g filter="url(#pile)">'
    for (a, c), (d, e), f in zip(cuts, cuts[1:], (TEAL, PURPLE, PINK, MANGO, COBALT)):
        b += f'<path d="M{a} -20H{d + 2}L{e + 2} {H + 20}H{c}Z" fill="{f}"/>'
    b += "</g>"
    for t, l in cuts[1:-1]:
        b += f'<path d="M{t} -20L{l} {H + 20}" stroke="#10163a" stroke-opacity=".45" stroke-width="5"/>'
        for o in (-11, 11):
            b += stitch(f"M{t + o} -20L{l + o} {H + 20}", OAT, 2.6, "9 7")
    letters = word(148, 72, 216, (232, 210, 210, 232), 74, 60, 34)
    b += '<g filter="url(#lift)"><g filter="url(#short)">' + "".join(f'<path d="{path(p)}" fill="#f3ead7"/>' for p in letters) + "</g></g>"
    b += "".join(stitch(path(inset(p, 11)), NAVY, 2.8, "9 7") for p in letters)
    save("fleece-blocks", b, pile("pile", .14, 4, 7, 0) + pile("short", .1, 5, 3, 5) + SOFT)


def print_():
    """An all-over printed pullover with a plain chest band."""
    rng = random.Random(5)
    colors = [TEAL, PINK, MANGO, OAT, COBALT, "#19a974", "#ef5a3c"]
    b = f'<g filter="url(#pile)">{rect(-20, -20, W + 40, H + 40, "#432a86")}'
    for row, y in enumerate((-22, 30, 82, 134, 186, 238, 290, 342)):
        for col in range(-1, 19):
            x, f, g = col * 72 + (row % 2) * 36, rng.choice(colors), rng.choice(colors)
            k = rng.randrange(6)
            if k == 0: b += f'<path d="M{x} {y + 40}l24 -38l24 38Z" fill="{f}"/>'
            elif k == 1: b += f'<path d="M{x} {y + 30}l12 -20l12 20l12 -20l12 20" fill="none" stroke="{f}" stroke-width="9" stroke-linejoin="round" stroke-linecap="round"/>'
            elif k == 2: b += rect(x + 4, y + 2, 38, 38, f, f'transform="rotate({rng.choice((0, 12, -14))} {x + 23} {y + 21})"') + rect(x + 14, y + 12, 18, 18, g)
            elif k == 3: b += f'<circle cx="{x + 24}" cy="{y + 21}" r="19" fill="{f}"/><circle cx="{x + 24}" cy="{y + 21}" r="8" fill="{g}"/>'
            elif k == 4: b += rect(x, y + 4, 48, 9, f) + rect(x, y + 18, 34, 9, g) + rect(x, y + 32, 48, 9, f)
            else: b += f'<path d="M{x + 24} {y}l21 21l-21 21l-21 -21Z" fill="{f}"/>'
    b += "</g>" + nylon(box(0, 92, W, 176), TEAL)
    b += stitch(f"M0 103H{W}M0 257H{W}", MANGO, 3)
    letters = word(76, 118, 124, (124, 110, 110, 124), 40, 33, 18)
    b += "".join(f'<path d="{path(p)}" fill="{OAT}"/>' for p in letters)
    b += text(1204, 195, 40, OAT, TAG, 600, 'text-anchor="end"')
    save("fleece-print", b, pile("pile", .17, 3, 2, 4) + SOFT + WEAVE)


for mode, ink, paper in (("light", "#17191d", "#f6f7f8"), ("dark", "#eceef1", "#14161a")):
    save(f"minimal-weight-{mode}", weight(ink, paper))
save("minimal-bar-light", bar("#17191d", "#5c636e", "#f6f7f8", "#e0e4e9", ["#257de0", "#f47230", "#00b894", "#f2a600", "#6a4ce2"]))
save("minimal-bar-dark", bar("#eceef1", "#a0a7b2", "#14161a", "#2a2e36", ["#338ced", "#e76624", "#00a888", "#d28e05", "#9887ef"]))
save("minimal-mondrian", stijl("#f4f0e6", "#14130f", "#d3261c", "#1c4a9e", "#f3c61a"))
vest()
blocks()
print_()

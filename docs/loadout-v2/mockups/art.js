// SVG art for the loadout mockups (docs/LOADOUT_V2.md §7). Every drawing is a
// function of the configuration it shows, so the bench, the kit screen's weapon
// card and the HUD draw the same rifle from the same parts.

const cls = (base, on) => (on ? `${base} sel` : base);

// ---------------------------------------------------------------- the rifle ---
// viewBox 0 0 1000 360, muzzle to the right. Returns { svg, anchors }.
function rifle(cfg, opts = {}) {
  const c = Object.assign({ receiver: "556", barrel: "standard", stock: "telescoping", optic: "reflex",
    magazine: "standard", bipod: false }, cfg);
  const sel = opts.sel || "";
  const R = {
    "556": { x0: 280, x1: 470, top: 120, mid: 150, bot: 180, bore: 9, brake: 26 },
    "300": { x0: 280, x1: 470, top: 120, mid: 150, bot: 180, bore: 10, brake: 22 },
    "308": { x0: 272, x1: 482, top: 116, mid: 150, bot: 186, bore: 12, brake: 30 },
    "50": { x0: 252, x1: 500, top: 106, mid: 150, bot: 196, bore: 16, brake: 46 },
  }[c.receiver];
  const { x0, x1, top, mid, bot } = R;
  const hgEnd = { compact: x1 + 140, standard: x1 + 215, marksman: x1 + 245 }[c.barrel];
  const bEnd = { compact: 720, standard: 812, marksman: 905 }[c.barrel] + (c.receiver === "50" ? 25 : 0);
  const boreY = 136;
  const railY = top - 10;
  let s = "";

  // Stock ---------------------------------------------------------------------
  const st = sel === "stock";
  s += `<g>`;
  if (c.stock === "telescoping") {
    s += `<rect class="${cls("part dark", st)}" x="${x0 - 100}" y="128" width="102" height="17" rx="3"/>`;
    s += `<path class="${cls("part", st)}" d="M${x0 - 72} 122 L${x0 - 160} 116 L${x0 - 172} 116 L${x0 - 172} 206 L${x0 - 158} 206 L${x0 - 118} 162 L${x0 - 72} 152 Z"/>`;
    s += `<rect class="${cls("part dark", st)}" x="${x0 - 184}" y="110" width="14" height="102" rx="4"/>`;
    s += `<path class="${cls("detail", st)}" d="M${x0 - 150} 130 L${x0 - 90} 132 M${x0 - 150} 142 L${x0 - 100} 143"/>`;
    s += `<rect class="${cls("part lite", st)}" x="${x0 - 112}" y="152" width="10" height="16" rx="2"/>`;
  } else if (c.stock === "standard") {
    s += `<path class="${cls("part", st)}" d="M${x0 + 2} 122 L${x0 - 196} 116 L${x0 - 204} 210 L${x0 - 150} 204 L${x0 + 2} ${bot - 6} Z"/>`;
    s += `<rect class="${cls("part dark", st)}" x="${x0 - 214}" y="112" width="14" height="102" rx="4"/>`;
    s += `<path class="${cls("detail", st)}" d="M${x0 - 180} 128 L${x0 - 20} 130 M${x0 - 150} 196 Q${x0 - 90} 170 ${x0 - 10} ${bot - 12}"/>`;
  } else {
    s += `<rect class="${cls("part dark", st)}" x="${x0 - 30}" y="126" width="32" height="20" rx="5"/>`;
    s += `<circle class="${cls("part lite", st)}" cx="${x0 - 30}" cy="136" r="6"/>`;
  }
  s += `</g>`;

  // Barrel and handguard ------------------------------------------------------
  const bt = sel === "barrel";
  const bh = R.bore;
  s += `<rect class="${cls("part dark", bt)}" x="${hgEnd - 4}" y="${boreY - bh / 2}" width="${bEnd - hgEnd - R.brake + 4}" height="${bh}" rx="2"/>`;
  s += `<rect class="${cls("part lite", bt)}" x="${bEnd - R.brake}" y="${boreY - bh / 2 - 5}" width="${R.brake}" height="${bh + 10}" rx="3"/>`;
  for (let i = 1; i < (c.receiver === "50" ? 5 : 3); i++) {
    s += `<line class="${cls("detail", bt)}" x1="${bEnd - R.brake + i * (R.brake / (c.receiver === "50" ? 5 : 3))}" y1="${boreY - bh / 2 - 3}" x2="${bEnd - R.brake + i * (R.brake / (c.receiver === "50" ? 5 : 3))}" y2="${boreY + bh / 2 + 3}"/>`;
  }
  s += `<path class="${cls("part", bt)}" d="M${x1 - 2} ${top + 2} L${hgEnd} ${top + 4} L${hgEnd} ${mid + 12} L${x1 - 2} ${mid + 12} Z"/>`;
  for (let x = x1 + 22; x < hgEnd - 20; x += 34) {
    s += `<rect class="${cls("part dark", bt)}" x="${x}" y="${top + 16}" width="20" height="9" rx="4"/>`;
    s += `<rect class="${cls("part dark", bt)}" x="${x}" y="${mid - 6}" width="20" height="9" rx="4"/>`;
  }

  // Receiver: upper, lower, grip, trigger guard, magwell ----------------------
  const rt = sel === "receiver";
  s += `<g>`;
  s += `<path class="${cls("part lite", rt)}" d="M${x0} ${top} L${x1} ${top} L${x1} ${mid} L${x0} ${mid} Z"/>`;
  s += `<path class="${cls("part", rt)}" d="M${x0 + 4} ${mid} L${x1 - 6} ${mid} L${x1 - 14} ${bot} L${x0 + 110} ${bot} L${x0 + 104} ${bot + 4} L${x0 + 60} ${bot + 2} L${x0 + 10} ${bot - 4} Z"/>`;
  s += `<path class="${cls("part dark", rt)}" d="M${x0 + 18} ${bot - 2} L${x0 + 58} ${bot - 2} L${x0 + 44} ${bot + 82} Q${x0 + 40} ${bot + 90} ${x0 + 30} ${bot + 88} L${x0 + 8} ${bot + 84} Q${x0 + 2} ${bot + 80} ${x0 + 4} ${bot + 72} Z"/>`;
  s += `<path class="${cls("detail", rt)}" d="M${x0 + 60} ${bot} L${x0 + 60} ${bot + 22} Q${x0 + 62} ${bot + 30} ${x0 + 76} ${bot + 30} L${x0 + 106} ${bot + 30} L${x0 + 108} ${bot}"/>`;
  s += `<path class="${cls("detail", rt)}" d="M${x0 + 72} ${bot + 2} Q${x0 + 78} ${bot + 12} ${x0 + 74} ${bot + 22}"/>`;
  s += `<path class="${cls("part", rt)}" d="M${x0 + 106} ${bot - 4} L${x0 + 168} ${bot - 4} L${x0 + 164} ${bot + 18} L${x0 + 110} ${bot + 18} Z"/>`;
  s += `<rect class="${cls("part dark", rt)}" x="${x0 + 110}" y="${top + 8}" width="${(x1 - x0) * 0.34}" height="${(mid - top) * 0.45}" rx="2"/>`;
  s += `<rect class="${cls("part dark", rt)}" x="${x0 - 4}" y="${top + 4}" width="16" height="9" rx="2"/>`;
  s += `<circle class="${cls("detail", rt)}" cx="${x0 + 26}" cy="${mid + 12}" r="4"/>`;
  s += `<circle class="${cls("detail", rt)}" cx="${x1 - 40}" cy="${mid + 10}" r="3"/>`;
  s += `</g>`;

  // Rail along the top -------------------------------------------------------
  s += `<rect class="part dark" x="${x0 + 6}" y="${railY}" width="${hgEnd - x0 - 14}" height="10" rx="1"/>`;
  for (let x = x0 + 10; x < hgEnd - 12; x += 9) s += `<rect x="${x}" y="${railY - 3}" width="5" height="4" fill="#3c464e"/>`;

  // Magazine -------------------------------------------------------------------
  const mt = sel === "magazine";
  const mw0 = x0 + 110, mw1 = x0 + 164, mTop = bot + 18;
  const L = {
    "556": { standard: 104, extended: 132, drum: 64 }, "300": { standard: 104, extended: 132, drum: 64 },
    "308": { standard: 58, extended: 94, drum: 58 }, "50": { standard: 54, extended: 82, drum: 62 },
  }[c.receiver][c.magazine];
  const curve = (c.receiver === "556" || c.receiver === "300") ? 0.2 : 0.06;
  if (c.magazine === "drum") {
    s += `<rect class="${cls("part", mt)}" x="${mw0 + 6}" y="${mTop - 2}" width="${mw1 - mw0 - 12}" height="26" rx="2"/>`;
    s += `<circle class="${cls("part", mt)}" cx="${(mw0 + mw1) / 2 + 4}" cy="${mTop + 24 + L}" r="${L}"/>`;
    s += `<circle class="${cls("detail", mt)}" cx="${(mw0 + mw1) / 2 + 4}" cy="${mTop + 24 + L}" r="${L * 0.68}"/>`;
    s += `<circle class="${cls("part lite", mt)}" cx="${(mw0 + mw1) / 2 + 4}" cy="${mTop + 24 + L}" r="${L * 0.2}"/>`;
  } else {
    const w = c.magazine === "extended" && (c.receiver === "556" || c.receiver === "300") ? 10 : 0;
    const a = mw0 + 6, b = mw1 - 6 + w, dx = L * curve;
    s += `<path class="${cls("part", mt)}" d="M${a} ${mTop - 2} L${b - w} ${mTop - 2} L${b} ${mTop + 14} L${b + dx} ${mTop + L - 6} Q${b + dx} ${mTop + L} ${b + dx - 6} ${mTop + L} L${a + dx + 6} ${mTop + L} Q${a + dx} ${mTop + L} ${a + dx} ${mTop + L - 6} Z"/>`;
    s += `<rect class="${cls("part dark", mt)}" x="${a + dx - 3}" y="${mTop + L - 4}" width="${b - a + 6}" height="9" rx="3"/>`;
    for (let i = 1; i <= 2; i++) {
      const f = 0.32 * i;
      s += `<line class="${cls("detail", mt)}" x1="${a + 8 + dx * f}" y1="${mTop + L * f}" x2="${b - 8 + dx * f}" y2="${mTop + L * f + 2}"/>`;
    }
  }

  // Optic -------------------------------------------------------------------------
  const ot = sel === "optic";
  if (c.optic === "iron") {
    s += `<path class="${cls("part", ot)}" d="M${x0 + 20} ${railY} L${x0 + 54} ${railY} L${x0 + 50} ${railY - 14} L${x0 + 26} ${railY - 14} Z"/>`;
    s += `<rect class="${cls("part lite", ot)}" x="${x0 + 32}" y="${railY - 30}" width="12" height="17" rx="2"/>`;
    s += `<circle cx="${x0 + 38}" cy="${railY - 22}" r="3" fill="#0e1113"/>`;
    s += `<path class="${cls("part", ot)}" d="M${hgEnd - 34} ${railY} L${hgEnd - 8} ${railY} L${hgEnd - 14} ${railY - 14} L${hgEnd - 28} ${railY - 14} Z"/>`;
    s += `<rect class="${cls("part lite", ot)}" x="${hgEnd - 24}" y="${railY - 32}" width="5" height="19"/>`;
  } else if (c.optic === "reflex") {
    const ox = x0 + 72;
    s += `<rect class="${cls("part", ot)}" x="${ox}" y="${railY - 10}" width="66" height="10" rx="2"/>`;
    s += `<path class="${cls("part lite", ot)}" d="M${ox + 4} ${railY - 10} L${ox + 4} ${railY - 42} Q${ox + 4} ${railY - 50} ${ox + 14} ${railY - 50} L${ox + 54} ${railY - 50} Q${ox + 64} ${railY - 50} ${ox + 64} ${railY - 40} L${ox + 64} ${railY - 10} Z"/>`;
    s += `<rect class="part glass" x="${ox + 12}" y="${railY - 43}" width="44" height="26" rx="3"/>`;
    s += `<circle cx="${ox + 34}" cy="${railY - 30}" r="2.6" fill="#ff5a4a"/>`;
  } else if (c.optic === "medium") {
    const ox = x0 + 44;
    s += `<rect class="${cls("part", ot)}" x="${ox + 18}" y="${railY - 10}" width="96" height="10" rx="2"/>`;
    s += `<rect class="${cls("part lite", ot)}" x="${ox + 10}" y="${railY - 36}" width="118" height="26" rx="5"/>`;
    s += `<path class="${cls("part", ot)}" d="M${ox + 118} ${railY - 40} L${ox + 150} ${railY - 46} L${ox + 150} ${railY - 2} L${ox + 118} ${railY - 6} Z"/>`;
    s += `<rect class="${cls("part", ot)}" x="${ox - 6}" y="${railY - 40}" width="18" height="34" rx="4"/>`;
    s += `<rect class="${cls("part dark", ot)}" x="${ox + 50}" y="${railY - 46}" width="26" height="10" rx="2"/>`;
    s += `<circle cx="${ox + 150}" cy="${railY - 24}" r="2" fill="#7ad0ff" opacity="0.6"/>`;
  } else {
    const ox = x0 + 8;
    s += `<rect class="${cls("part dark", ot)}" x="${ox + 70}" y="${railY - 14}" width="16" height="14" rx="2"/>`;
    s += `<rect class="${cls("part dark", ot)}" x="${ox + 186}" y="${railY - 14}" width="16" height="14" rx="2"/>`;
    s += `<rect class="${cls("part lite", ot)}" x="${ox + 20}" y="${railY - 34}" width="230" height="20" rx="8"/>`;
    s += `<path class="${cls("part", ot)}" d="M${ox + 222} ${railY - 34} L${ox + 288} ${railY - 50} L${ox + 288} ${railY + 2} L${ox + 222} ${railY - 14} Z"/>`;
    s += `<path class="${cls("part", ot)}" d="M${ox + 30} ${railY - 34} L${ox - 22} ${railY - 44} L${ox - 22} ${railY - 4} L${ox + 30} ${railY - 14} Z"/>`;
    s += `<rect class="${cls("part", ot)}" x="${ox + 114}" y="${railY - 54}" width="24" height="22" rx="3"/>`;
    s += `<rect class="${cls("part dark", ot)}" x="${ox + 110}" y="${railY - 60}" width="32" height="8" rx="3"/>`;
    s += `<circle class="${cls("part", ot)}" cx="${ox + 126}" cy="${railY - 24}" r="9"/>`;
  }

  // Bipod ---------------------------------------------------------------------------
  const pt = sel === "bipod";
  const bx = hgEnd - 46;
  if (c.bipod) {
    s += `<rect class="${cls("part dark", pt)}" x="${bx - 8}" y="${mid + 12}" width="34" height="10" rx="2"/>`;
    s += `<path class="${cls("part", pt)}" d="M${bx} ${mid + 20} L${bx + 10} ${mid + 20} L${bx + 44} ${mid + 108} L${bx + 34} ${mid + 110} Z"/>`;
    s += `<path class="${cls("part lite", pt)}" d="M${bx + 10} ${mid + 20} L${bx + 20} ${mid + 20} L${bx + 66} ${mid + 104} L${bx + 56} ${mid + 108} Z"/>`;
    s += `<rect class="${cls("part dark", pt)}" x="${bx + 28}" y="${mid + 106}" width="22" height="7" rx="3"/>`;
    s += `<rect class="${cls("part dark", pt)}" x="${bx + 52}" y="${mid + 102}" width="22" height="7" rx="3"/>`;
  } else if (opts.ghostBipod) {
    s += `<path d="M${bx} ${mid + 20} L${bx + 44} ${mid + 108} M${bx + 14} ${mid + 20} L${bx + 62} ${mid + 104}" stroke="${pt ? "#e2a344" : "#3a444c"}" stroke-width="6" stroke-dasharray="6 5" fill="none" stroke-linecap="round"/>`;
  }

  const anchors = {
    stock: c.stock === "none" ? [x0 - 26, 128] : [x0 - 130, 120],
    receiver: [x0 + 70, top + 6],
    optic: c.optic === "iron" ? [x0 + 38, railY - 30] : [x0 + 110, railY - 44],
    barrel: [(hgEnd + bEnd) / 2, boreY - bh / 2],
    magazine: c.magazine === "drum" ? [mw1 + L * 0.7, mTop + 24 + L * 1.4] : [mw1 + L * curve, mTop + L * 0.8],
    bipod: [bx + 50, mid + 92],
    grip: [x0 + 26, bot + 60],
  };
  return { svg: s, anchors, ends: { muzzle: bEnd, stock: x0 - 214 } };
}

// --------------------------------------------------------------- the pump ---
// viewBox 0 0 1000 360. Shells drawn in a cut-away of the tube: what it holds is visible.
function pump(cfg, opts = {}) {
  const c = Object.assign({ receiver: "12ga", barrel: "standard", stock: "full", tube: "full" }, cfg);
  const sel = opts.sel || "";
  const H = c.receiver === "hesh";
  const x0 = H ? 290 : 300, x1 = H ? 492 : 470;
  const top = H ? 104 : 116, bot = H ? 184 : 172;
  const bTop = H ? 108 : 120, bH = H ? 30 : 15;
  const bEnd = { compact: 700, standard: 822, long: 922 }[c.barrel];
  const tTop = bTop + bH + 2, tH = H ? 28 : 16;
  const tEnd = (H ? { short: 622, full: 742 } : { short: 642, full: 774 })[c.tube];
  const cap = H ? (c.tube === "full" ? 2 : 1) : (c.tube === "full" ? 8 : 5);
  let s = "";

  const st = sel === "stock";
  if (c.stock === "full") {
    s += `<path class="${cls("part", st)}" d="M${x0 + 2} ${top + 8} L${x0 - 70} ${top + 18} L${x0 - 196} ${top + 22} L${x0 - 204} ${top + 104} L${x0 - 150} ${top + 98} L${x0 - 60} ${bot - 6} L${x0 + 2} ${bot - 4} Z"/>`;
    s += `<rect class="${cls("part dark", st)}" x="${x0 - 216}" y="${top + 16}" width="14" height="94" rx="4"/>`;
    s += `<path class="${cls("detail", st)}" d="M${x0 - 180} ${top + 36} L${x0 - 40} ${top + 30} M${x0 - 150} ${top + 86} Q${x0 - 90} ${top + 70} ${x0 - 20} ${bot - 16}"/>`;
  } else {
    s += `<rect class="${cls("part dark", st)}" x="${x0 - 14}" y="${top + 12}" width="18" height="${bot - top - 24}" rx="5"/>`;
    s += `<path class="${cls("part", st)}" d="M${x0 + 4} ${bot - 6} L${x0 + 44} ${bot - 6} L${x0 + 30} ${bot + 84} Q${x0 + 26} ${bot + 92} ${x0 + 16} ${bot + 90} L${x0 - 8} ${bot + 84} Q${x0 - 14} ${bot + 80} ${x0 - 12} ${bot + 70} Z"/>`;
  }

  const bt = sel === "barrel";
  s += `<rect class="${cls("part dark", bt)}" x="${x1 - 4}" y="${bTop}" width="${bEnd - x1 + 4}" height="${bH}" rx="3"/>`;
  s += `<rect class="${cls("part lite", bt)}" x="${x1}" y="${bTop - 4}" width="${bEnd - x1 - 6}" height="4" rx="1"/>`;
  s += `<circle class="${cls("part lite", bt)}" cx="${bEnd - 8}" cy="${bTop - 6}" r="3"/>`;
  s += `<rect class="${cls("part", bt)}" x="${bEnd - 10}" y="${bTop - 2}" width="12" height="${bH + 4}" rx="2"/>`;

  const tt = sel === "tube";
  s += `<rect class="${cls("part", tt)}" x="${x1 - 4}" y="${tTop}" width="${tEnd - x1 + 4}" height="${tH}" rx="${tH / 2}"/>`;
  s += `<rect class="${cls("part lite", tt)}" x="${tEnd - 12}" y="${tTop - 3}" width="14" height="${tH + 6}" rx="4"/>`;
  for (let x = x1 + 170; x < tEnd - 24; x += 26) s += `<circle class="${cls("detail", tt)}" cx="${x}" cy="${tTop + tH / 2}" r="1.6"/>`;

  const ft = sel === "pump";
  const f0 = x1 + 40, f1 = x1 + 156;
  s += `<rect class="${cls("part", ft)}" x="${f0}" y="${tTop - 6}" width="${f1 - f0}" height="${tH + 14}" rx="6"/>`;
  for (let x = f0 + 10; x < f1 - 6; x += 12) s += `<line class="${cls("detail", ft)}" x1="${x}" y1="${tTop - 2}" x2="${x}" y2="${tTop + tH + 4}"/>`;

  const rt = sel === "receiver";
  s += `<path class="${cls("part lite", rt)}" d="M${x0} ${top + 10} Q${x0} ${top} ${x0 + 12} ${top} L${x1} ${top} L${x1} ${bot} L${x0 + 10} ${bot} Q${x0} ${bot} ${x0} ${bot - 10} Z"/>`;
  s += `<rect class="${cls("part dark", rt)}" x="${x0 + 60}" y="${top + 12}" width="${(x1 - x0) * 0.42}" height="${(bot - top) * 0.32}" rx="3"/>`;
  s += `<path class="${cls("detail", rt)}" d="M${x0 + 70} ${bot} L${x0 + 70} ${bot + 22} Q${x0 + 72} ${bot + 30} ${x0 + 86} ${bot + 30} L${x0 + 124} ${bot + 30} L${x0 + 126} ${bot}"/>`;
  s += `<path class="${cls("detail", rt)}" d="M${x0 + 84} ${bot + 2} Q${x0 + 90} ${bot + 12} ${x0 + 86} ${bot + 22}"/>`;
  s += `<rect class="${cls("part dark", rt)}" x="${x0 + 130}" y="${bot - 12}" width="${x1 - x0 - 150}" height="8" rx="2"/>`;

  const anchors = {
    stock: c.stock === "full" ? [x0 - 120, top + 20] : [x0 + 20, bot + 60],
    receiver: [x0 + 100, top],
    barrel: [(x1 + bEnd) / 2 + 60, bTop - 4],
    tube: [tEnd - 40, tTop + tH],
    pump: [(f0 + f1) / 2, tTop + tH + 8],
  };
  return { svg: s, anchors, cap };
}

// ------------------------------------------------------------------ pistol ---
function pistol() {
  return `<path class="part lite" d="M30 30 L190 30 L190 62 L30 62 Z"/>
    <path class="part" d="M40 62 L120 62 L118 74 L84 76 L74 140 Q72 148 62 148 L44 146 Q36 144 38 134 Z"/>
    <path class="detail" d="M84 64 L84 80 Q86 88 98 88 L116 88 L118 62"/>
    <rect class="part dark" x="186" y="38" width="8" height="18" rx="2"/>
    <line class="detail" x1="60" y1="40" x2="120" y2="40"/><line class="detail" x1="60" y1="48" x2="120" y2="48"/>`;
}

// ----------------------------------------------------------------- items ---
// Drawn in a w x h box at (x, y).
function item(kind, x, y, w, h, opts = {}) {
  const cx = x + w / 2;
  const g = opts.ghost ? ` opacity="0.55"` : "";
  if (kind === "mag" || kind === "mag60" || kind === "mag308" || kind === "mag50") {
    const ww = kind === "mag60" ? w * 0.62 : w * 0.46, hh = kind === "mag308" || kind === "mag50" ? h * 0.62 : h * 0.8;
    const lx = cx - ww / 2, ty = y + h - hh - 6;
    return `<g${g}><path d="M${lx} ${ty} L${lx + ww} ${ty} L${lx + ww + ww * 0.18} ${ty + hh} L${lx + ww * 0.18} ${ty + hh} Z" fill="#3b444b" stroke="#6a7882" stroke-width="1.2"/>
      <rect x="${lx + ww * 0.12}" y="${ty + hh - 4}" width="${ww * 1.06}" height="7" rx="2" fill="#2a3035" stroke="#6a7882"/>
      <rect x="${lx + 3}" y="${ty - 5}" width="${ww - 6}" height="6" rx="1" fill="#c9a54a"/></g>`;
  }
  if (kind === "pmag") {
    const ww = w * 0.3, hh = h * 0.5, lx = cx - ww / 2, ty = y + h - hh - 8;
    return `<g${g}><rect x="${lx}" y="${ty}" width="${ww}" height="${hh}" rx="2" fill="#353d43" stroke="#6a7882" stroke-width="1.2"/>
      <rect x="${lx - 2}" y="${ty + hh - 4}" width="${ww + 4}" height="6" rx="2" fill="#2a3035" stroke="#6a7882"/>
      <rect x="${lx + 3}" y="${ty - 4}" width="${ww - 6}" height="5" rx="1" fill="#c9a54a"/></g>`;
  }
  if (kind === "frag") {
    const r = Math.min(w, h) * 0.26, cy = y + h - r - 10;
    return `<g${g}><circle cx="${cx}" cy="${cy}" r="${r}" fill="#55613f" stroke="#8b9a66" stroke-width="1.2"/>
      <rect x="${cx - r * 0.35}" y="${cy - r - 9}" width="${r * 0.7}" height="10" rx="2" fill="#6b7480" stroke="#8b97a0"/>
      <path d="M${cx + r * 0.35} ${cy - r - 6} Q${cx + r * 1.2} ${cy - r} ${cx + r * 0.9} ${cy}" stroke="#8b97a0" stroke-width="3" fill="none"/>
      <circle cx="${cx - r * 0.55}" cy="${cy - r - 4}" r="4" fill="none" stroke="#c9a54a" stroke-width="1.5"/></g>`;
  }
  if (kind === "shells") {
    let s = `<g${g}>`;
    const n = 6, sw = Math.min(w * 0.12, 9), gap = 2, tot = n * sw + (n - 1) * gap, lx = cx - tot / 2, hh = h * 0.42, ty = y + h - hh - 10;
    s += `<rect x="${lx - 5}" y="${ty + hh * 0.35}" width="${tot + 10}" height="${hh * 0.4}" rx="3" fill="#2a3035" stroke="#55616a"/>`;
    for (let i = 0; i < n; i++) s += `<rect x="${lx + i * (sw + gap)}" y="${ty}" width="${sw}" height="${hh}" rx="2" fill="#b5443a"/><rect x="${lx + i * (sw + gap)}" y="${ty + hh - 6}" width="${sw}" height="6" fill="#c9a54a"/>`;
    return s + `</g>`;
  }
  if (kind === "hesh") {
    let s = `<g${g}>`;
    const sw = w * 0.22, hh = h * 0.6, ty = y + h - hh - 8;
    for (let i = 0; i < 2; i++) {
      const lx = cx - sw - 2 + i * (sw + 4);
      s += `<rect x="${lx}" y="${ty}" width="${sw}" height="${hh}" rx="${sw / 2.4}" fill="#7d7046"/><rect x="${lx}" y="${ty + hh - 10}" width="${sw}" height="10" rx="2" fill="#c9a54a"/>`;
    }
    return s + `</g>`;
  }
  if (kind === "drum") {
    const r = Math.min(w / 2, h) * 0.44, cy = y + h / 2 + 4;
    return `<g${g}><circle cx="${cx}" cy="${cy}" r="${r}" fill="#3b444b" stroke="#6a7882" stroke-width="1.4"/>
      <circle cx="${cx}" cy="${cy}" r="${r * 0.66}" fill="none" stroke="#56636d"/><circle cx="${cx}" cy="${cy}" r="${r * 0.18}" fill="#56636d"/>
      <rect x="${cx - 10}" y="${cy - r - 12}" width="20" height="14" rx="2" fill="#c9a54a"/></g>`;
  }
  return "";
}

// ------------------------------------------------------------- the rig ---
// A plate carrier's front, flattened: four chest slots between the shoulder straps,
// three cummerbund slots each side. viewBox 0 0 560 420.
// slots: array of 10 { kind, n? } | null, chest 0-3 left to right, cummerbund 4-9 left to right.
const RIG = (() => {
  const chest = [0, 1, 2, 3].map((i) => ({ x: 160 + i * 62, y: 112, w: 56, h: 128, zone: "chest", label: `C${i + 1}` }));
  const left = [0, 1, 2].map((i) => ({ x: 20 + i * 46, y: 260, w: 42, h: 96, zone: "cummerbund", label: `W${i + 1}` }));
  const right = [0, 1, 2].map((i) => ({ x: 404 + i * 46, y: 260, w: 42, h: 96, zone: "cummerbund", label: `W${i + 4}` }));
  return [...chest, ...left, ...right];
})();

function rig(slots, opts = {}) {
  const hl = opts.highlight || {};
  let s = "";
  // straps
  s += `<path d="M150 8 L196 8 L206 104 L156 104 Z" fill="#2a3127" stroke="#4a5644" stroke-width="1.4"/>`;
  s += `<path d="M410 8 L364 8 L354 104 L404 104 Z" fill="#2a3127" stroke="#4a5644" stroke-width="1.4"/>`;
  // cummerbund wings and front plate
  s += `<path d="M8 250 Q140 232 280 236 Q420 232 552 250 L552 366 Q420 352 280 356 Q140 352 8 366 Z" fill="#283023" stroke="#4a5644" stroke-width="1.4"/>`;
  s += `<path d="M140 100 Q280 86 420 100 L428 300 Q280 316 132 300 Z" fill="#313a2c" stroke="#55644d" stroke-width="1.6"/>`;
  s += `<path d="M150 252 L410 252" stroke="#4a5644" stroke-dasharray="4 4"/>`;
  for (let i = 0; i < 6; i++) s += `<line x1="${148 + i * 52}" y1="262" x2="${148 + i * 52}" y2="292" stroke="#3f4a39" stroke-width="5"/>`;
  s += `<text x="280" y="288" text-anchor="middle" fill="#55644d" font-size="11" letter-spacing="3">PLATE CARRIER</text>`;
  s += `<text x="81" y="386" text-anchor="middle" fill="#6d7a73" font-size="11" letter-spacing="2.5">CUMMERBUND · LEFT</text>`;
  s += `<text x="479" y="386" text-anchor="middle" fill="#6d7a73" font-size="11" letter-spacing="2.5">CUMMERBUND · RIGHT</text>`;
  s += `<text x="280" y="34" text-anchor="middle" fill="#6d7a73" font-size="11" letter-spacing="2.5">CHEST · BETWEEN THE STRAPS</text>`;

  // drum spans: an item with span 2 at slot i covers i and i+1
  const covered = new Set();
  slots.forEach((it, i) => { if (it && it.span === 2) covered.add(i + 1); });
  RIG.forEach((r, i) => {
    if (covered.has(i)) return;
    const it = slots[i];
    const span = it && it.span === 2 ? 2 : 1;
    const w = span === 2 ? r.w * 2 + 6 : r.w;
    const state = hl[i];
    const stroke = state === "ok" ? "#72c48f" : state === "bad" ? "#e2705f" : state === "target" ? "#e2a344" : it ? "#5f6d62" : "#4c5852";
    const fill = state === "ok" ? "rgba(114,196,143,0.12)" : state === "bad" ? "rgba(226,112,95,0.12)" : state === "target" ? "rgba(226,163,68,0.16)" : it ? "#2c352a" : "rgba(20,24,22,0.6)";
    const dash = it || state ? "" : ` stroke-dasharray="5 4"`;
    s += `<rect x="${r.x}" y="${r.y}" width="${w}" height="${r.h}" rx="6" fill="${fill}" stroke="${stroke}" stroke-width="${state ? 2.2 : 1.4}"${dash}/>`;
    s += `<rect x="${r.x + 3}" y="${r.y + 3}" width="${w - 6}" height="12" rx="3" fill="${it ? "#3a4536" : "transparent"}"/>`;
    if (it) {
      s += item(it.kind, r.x, r.y + 10, w, r.h - 10, { ghost: it.ghost });
      if (it.n) s += `<text x="${r.x + w / 2}" y="${r.y + r.h - 4}" text-anchor="middle" fill="#cfd6da" font-family="JetBrains Mono" font-size="10.5">${it.n}</text>`;
    } else if (!state) {
      s += `<text x="${r.x + w / 2}" y="${r.y + r.h / 2 + 6}" text-anchor="middle" fill="#4f5c55" font-size="20">+</text>`;
    }
    s += `<text x="${r.x + 5}" y="${r.y + 12}" fill="#7f8c84" font-family="JetBrains Mono" font-size="9">${r.label}${span === 2 ? "+" + RIG[i + 1].label : ""}</text>`;
  });
  return s;
}

// ---------------------------------------------------------------- the body ---
// viewBox 0 0 400 760, front view. armour: { helmet, vest, modules: [] }; tint: region -> colour.
const TIER = { 1: "#b9a77a", 2: "#7f8c5c", 3: "#59616a" };
const PROT = { helmet: { standard: 1, heavy: 3 }, vest: { light: 1, medium: 2, heavy: 3 } };

function mirror(d) { // mirrors an absolute "M x y L x y ..." path around x = 200
  return d.replace(/(-?\d+(?:\.\d+)?) (-?\d+(?:\.\d+)?)/g, (m, x, y) => `${400 - parseFloat(x)} ${y}`);
}

function soldier(armour, opts = {}) {
  const a = Object.assign({ helmet: "standard", vest: "none", modules: [] }, armour);
  const mods = new Set(a.modules);
  const sel = opts.sel || "";
  const fade = opts.regionFill || null; // region -> colour override (HUD)
  const body = "#363e37", edge = "#4b564c", dark = "#262c28";
  let s = "";
  const P = (d, fill, stroke = edge, extra = "") => `<path d="${d}" fill="${fill}" stroke="${stroke}" stroke-width="1.4" stroke-linejoin="round"${extra}/>`;
  const regionFill = (r, base) => (fade && fade[r]) || base;

  // base body
  const armL = "M138 166 L116 172 L102 290 L128 293 L142 206 Z";
  const foreL = "M102 290 L128 293 L124 402 L100 400 Z";
  const thighL = "M142 378 L198 378 L194 540 L150 540 Z";
  const shinL = "M150 540 L194 540 L188 690 L156 690 Z";
  const bootL = "M152 686 L192 686 L196 728 L138 728 Q136 712 152 706 Z";
  for (const d of [armL, foreL]) { s += P(d, regionFill("arms", body)); s += P(mirror(d), regionFill("arms", body)); }
  s += `<ellipse cx="111" cy="418" rx="13" ry="18" fill="${dark}" stroke="${edge}"/><ellipse cx="289" cy="418" rx="13" ry="18" fill="${dark}" stroke="${edge}"/>`;
  s += P(thighL, regionFill("legs", body)); s += P(mirror(thighL), regionFill("legs", body));
  s += P(shinL, regionFill("legs", body)); s += P(mirror(shinL), regionFill("legs", body));
  s += P(bootL, dark); s += P(mirror(bootL), dark);
  s += `<rect x="148" y="522" width="48" height="40" rx="12" fill="${dark}" stroke="${edge}"/><rect x="204" y="522" width="48" height="40" rx="12" fill="${dark}" stroke="${edge}"/>`;
  s += P("M144 326 L256 326 L262 384 L138 384 Z", regionFill("groin", body));
  s += P("M134 164 Q200 146 266 164 L270 198 L258 330 L142 330 L130 198 Z", regionFill("torso", body));
  s += `<rect x="186" y="118" width="28" height="36" rx="6" fill="${regionFill("neck", body)}" stroke="${edge}"/>`;
  s += `<ellipse cx="200" cy="88" rx="32" ry="38" fill="${regionFill("head", "#2f3631")}" stroke="${edge}" stroke-width="1.4"/>`;
  s += `<rect x="172" y="80" width="56" height="16" rx="7" fill="#1d2326" stroke="#56636d"/><rect x="176" y="83" width="22" height="10" rx="4" fill="#3b5361"/><rect x="202" y="83" width="22" height="10" rx="4" fill="#3b5361"/>`;
  s += P("M134 330 L266 330 L266 344 L134 344 Z", "#2a302b");
  s += `<rect x="190" y="331" width="20" height="12" rx="2" fill="#4a5158" stroke="#2a302b"/>`;

  if (fade) return s; // HUD doll: regions only

  // armour pieces
  const on = (region) => sel === region;
  const A = (d, prot, region, extra = "") => P(d, TIER[prot], on(region) ? "#e2a344" : "#1d2220", extra + (on(region) ? ` style="filter:drop-shadow(0 0 6px rgba(226,163,68,.55))"` : ""));
  if (mods.has("legs")) { const d = "M144 394 L198 394 L194 498 L150 498 Z"; s += A(d, 1, "legs") + A(mirror(d), 1, "legs"); }
  if (mods.has("arms")) { const d = "M136 174 L116 178 L108 252 L134 256 L142 206 Z"; s += A(d, 1, "arms") + A(mirror(d), 1, "arms"); }
  if (mods.has("groin")) s += A("M170 334 L230 334 L224 384 Q200 398 176 384 Z", 1, "groin");
  if (a.vest !== "none") {
    const p = PROT.vest[a.vest];
    if (a.vest === "light") s += A("M150 168 L250 168 L254 306 L146 306 Z", p, "torso");
    else s += A("M146 162 Q200 152 254 162 L262 322 L138 322 Z", p, "torso");
    if (a.vest === "heavy") s += A("M156 322 L244 322 L236 356 L164 356 Z", p, "torso");
    s += `<path d="M160 190 L240 190 M160 214 L240 214" stroke="#1d2220" stroke-opacity="0.5" stroke-width="1.2"/>`;
  }
  if (mods.has("neck")) s += A("M174 128 L226 128 L236 162 L164 162 Z", 1, "neck");
  if (a.helmet === "standard") {
    s += A("M161 100 Q156 46 200 42 Q244 46 239 100 L229 100 Q227 78 200 76 Q173 78 171 100 Z", 1, "head");
    s += `<rect x="190" y="50" width="20" height="12" rx="2" fill="#2a3035" stroke="#1d2220"/>`;
    s += `<path d="M168 70 Q200 58 232 70" stroke="#1d2220" stroke-opacity="0.45" fill="none"/>`;
  } else if (a.helmet === "heavy") {
    s += A("M156 98 Q154 38 200 36 Q246 38 244 98 L248 106 L152 106 Z", 3, "head");
    s += `<ellipse cx="158" cy="98" rx="10" ry="16" fill="#4a5158" stroke="#1d2220"/><ellipse cx="242" cy="98" rx="10" ry="16" fill="#4a5158" stroke="#1d2220"/>`;
    s += `<rect x="166" y="72" width="68" height="34" rx="8" fill="#26343d" fill-opacity="0.85" stroke="#1d2220"/>`;
  }

  // the rig, worn: straps and the ten slots in miniature
  if (opts.rig) {
    s += `<path d="M162 160 L176 160 L178 266 L164 266 Z M238 160 L224 160 L222 266 L236 266 Z" fill="#2a3127" stroke="#4a5644"/>`;
    s += `<path d="M136 262 L264 262 L266 318 L134 318 Z" fill="#283023" stroke="#4a5644"/>`;
    opts.rig.forEach((it, i) => {
      let x, y, w, h;
      if (i < 4) { x = 178 + i * 11; y = 196; w = 10; h = 30; } else if (i < 7) { x = 138 + (i - 4) * 16; y = 270; w = 14; h = 40; } else { x = 214 + (i - 7) * 16; y = 270; w = 14; h = 40; }
      if (i < 4) { x = 179 + (i % 4) * 11; }
      const col = !it ? "transparent" : it.kind === "frag" ? "#55613f" : it.kind === "pmag" ? "#4a5359" : "#3b444b";
      if (it && it.span === 2) w = w * 2 + 1;
      s += `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="2" fill="${col}" stroke="${it ? "#6a7882" : "#3f4a42"}" stroke-dasharray="${it ? "" : "2 2"}"/>`;
    });
  }
  return s;
}

// anchors for callouts on the body, viewBox units
const BODY_ANCHORS = { head: [222, 56], neck: [214, 140], arms: [116, 220], torso: [236, 236], groin: [214, 358], legs: [178, 450] };

if (typeof module !== "undefined") module.exports = { rifle, pump, pistol, item, rig, RIG, soldier, BODY_ANCHORS, TIER };

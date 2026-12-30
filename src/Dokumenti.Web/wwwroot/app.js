"use strict";
const $ = (s, el = document) => el.querySelector(s);
const sostojba = { status: "", q: "", tip: "", prikazani: 50, cekor: 50, tipovi: [], tekoven: null, izmeneto: false };

// македонски запис 25.930,50 (рачно, за да не зависи од јазичните податоци на прелистувачот)
const mkd = { format: (n) => { const [c, d] = Math.abs(n).toFixed(2).split("."); return (n < 0 ? "-" : "") + c.replace(/\B(?=(\d{3})+(?!\d))/g, ".") + "," + d; } };

async function api(pateka, opcii = {}) {
  const r = await fetch(pateka, opcii);
  const telo = r.headers.get("content-type")?.includes("json") ? await r.json() : null;
  if (!r.ok) throw new Error(telo?.greshka || `Грешка ${r.status}`);
  return telo;
}

function el(tag, svojstva = {}, ...deca) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(svojstva)) {
    if (k === "class") e.className = v; else e.setAttribute(k, v);
  }
  for (const d of deca) if (d != null && d !== "") e.append(d);
  return e;
}

const datumMk = (iso) => /^\d{4}-\d{2}-\d{2}$/.test(iso || "") ? iso.split("-").reverse().join(".") : "";
const iznosMk = (n, v) => n == null ? "" : `${mkd.format(n)} ${v === "MKD" ? "ден." : (v || "")}`.trim();
const golemaBukva = (s) => s ? s[0].toUpperCase() + s.slice(1) : s;
const naslov = (tipIme, broj, ime) => broj ? `${golemaBukva(tipIme)} ${broj}` : `${golemaBukva(tipIme)} · ${ime}`;

// ---------- здравје ----------
async function zdravje() {
  const p = $("#zdravje");
  try {
    const z = await api("api/zdravje");
    p.textContent = z.ok
      ? `OCR подготвен (${z.ocrJazici})${z.lokalenModel ? " · локален модел вклучен" : ""}${z.skenerPapka ? " · скенер-папка вклучена" : ""}`
      : `OCR јазиците ${z.ocrJazici} не се сите инсталирани`;
    p.className = "podnaslov " + (z.ok ? "" : "lose");
  } catch { p.textContent = "OCR сервисот не одговара"; p.className = "podnaslov lose"; }
}

// ---------- прием ----------
const zona = $("#zona"), vlez = $("#fajlovi"), lista = $("#prikacuvanja");
vlez.addEventListener("change", () => { prikaci([...vlez.files]); vlez.value = ""; });
["dragenter", "dragover"].forEach(t => zona.addEventListener(t, e => { e.preventDefault(); zona.classList.add("nad"); }));
["dragleave", "drop"].forEach(t => zona.addEventListener(t, e => { e.preventDefault(); zona.classList.remove("nad"); }));
zona.addEventListener("drop", e => prikaci([...e.dataTransfer.files]));
$("#prikacuvanja-chisti").addEventListener("click", () => {
  lista.querySelectorAll("li:not(.vo-tek)").forEach(li => li.remove());
  azurirajZbir();
});

function azurirajZbir() {
  const site = lista.querySelectorAll("li").length, vo = lista.querySelectorAll("li.vo-tek").length;
  $("#prikacuvanja-glava").hidden = site === 0;
  $("#prikacuvanja-zbir").textContent = vo ? `Се обработуваат ${vo} од ${site}` : `Обработени ${site}`;
  $("#prikacuvanja-chisti").hidden = vo === site;
}

async function prikaci(fajlovi) {
  // сите добиваат ред веднаш, за да се види колку чекаат
  const redovi = fajlovi.map(f => {
    const status = el("span", { class: "ceka" }, el("span", { class: "vrtelka", "aria-hidden": "true" }), "Чека");
    const li = el("li", { class: "vo-tek" }, el("span", { class: "ime" }, f.name), status);
    lista.prepend(li);
    return { f, li, status };
  });
  azurirajZbir();
  for (const { f, li, status } of redovi) {
    status.lastChild.textContent = "Се чита…";
    const fd = new FormData();
    fd.append("file", f, f.name);
    try {
      const [r] = await api("api/dokumenti", { method: "POST", body: fd });
      if (!r.ok) throw new Error(r.greshka);
      const d = r.dokument;
      status.className = d.status === "arhivirano" ? "ok" : "ceka";
      status.textContent = d.status === "arhivirano" ? `${golemaBukva(d.tipIme)}, архивирано`
        : d.status === "duplikat" ? "Веќе постои" : `${golemaBukva(d.tipIme)}, за проверка`;
      const kopce = el("button", { type: "button", class: "kopce tivko malo" }, "Отвори");
      kopce.addEventListener("click", () => otvori(d.duplikatOd || d.id));
      li.append(kopce);
    } catch (e) { status.className = "lose"; status.textContent = e.message; }
    li.classList.remove("vo-tek");
    azurirajZbir();
    osvezi();
  }
}

// ---------- листа ----------
document.querySelectorAll("#filtri button").forEach(b => b.addEventListener("click", () => {
  document.querySelectorAll("#filtri button").forEach(x => x.setAttribute("aria-selected", x === b));
  sostojba.status = b.dataset.status; osvezi(true);
}));
let tajmer;
$("#q").addEventListener("input", e => { clearTimeout(tajmer); tajmer = setTimeout(() => { sostojba.q = e.target.value.trim(); osvezi(true); }, 250); });
$("#tip").addEventListener("change", e => { sostojba.tip = e.target.value; osvezi(true); });
$("#ushte").addEventListener("click", () => { sostojba.prikazani += sostojba.cekor; osvezi(); });

/** od_pocetok = нов филтер (назад на првите 50); инаку ги задржува сите веќе прикажани редови. */
async function osvezi(odPocetok = false) {
  if (odPocetok) sostojba.prikazani = sostojba.cekor;
  const par = new URLSearchParams({ q: sostojba.q, status: sostojba.status, tip: sostojba.tip, limit: sostojba.prikazani, offset: 0 });
  const [rez, stat] = await Promise.all([api("api/dokumenti?" + par), api("api/statistika")]);
  const tb = $("#redovi");
  tb.replaceChildren(...rez.redovi.map(red));
  const prazno = $("#prazno");
  prazno.hidden = rez.redovi.length > 0;
  prazno.textContent = sostojba.q || sostojba.tip || sostojba.status
    ? (sostojba.q ? `Нема документи за „${sostojba.q}“.` : "Нема документи со овој филтер.")
    : "Сè уште нема документи. Прикачи скен погоре или стави го во скенер-папката.";
  $("#ushte").hidden = rez.redovi.length >= rez.vkupno;
  const vk = Object.values(stat).reduce((a, b) => a + b, 0);
  document.querySelectorAll("#filtri button").forEach(b => {
    const n = b.dataset.status ? (stat[b.dataset.status] || 0) : vk;
    b.querySelector("span").textContent = n ? String(n) : "";
  });
}

function red(d) {
  const ime = d.izdavac || d.partner;
  const tr = el("tr", { tabindex: "0" },
    el("td", { class: "k-naslov", "aria-hidden": "true" }, naslov(d.tipIme, d.broj, d.originalnoIme)),
    el("td", { class: "k-datum" }, datumMk(d.datum) || el("span", { class: "sporedno" }, "без датум")),
    el("td", { class: "k-tip" }, golemaBukva(d.tipIme)),
    el("td", { class: "k-broj" }, d.broj),
    el("td", { class: "k-ime" }, ime || el("span", { class: "sporedno" }, d.originalnoIme),
      d.izdavac && d.partner ? el("span", { class: "sporedno" }, d.partner) : null),
    el("td", { class: "desno k-iznos" }, iznosMk(d.iznos, d.valuta)),
    el("td", { class: "k-status" }, el("span", { class: "znacka " + d.status }, d.statusIme),
      d.zabeleshka && d.status === "za_proverka" ? el("span", { class: "sporedno" }, d.zabeleshka) : null),
    el("td", { class: "k-strelka", "aria-hidden": "true" }, "›"));
  tr.setAttribute("aria-label", `${naslov(d.tipIme, d.broj, d.originalnoIme)}, ${ime || ""}, ${d.statusIme}`);
  tr.addEventListener("click", () => otvori(d.id));
  tr.addEventListener("keydown", e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); otvori(d.id); } });
  return tr;
}

// ---------- детали ----------
const dlg = $("#detali"), forma = $("#d-forma");
async function otvori(id) {
  const d = await api(`api/dokumenti/${id}`);
  sostojba.tekoven = d;
  sostojba.izmeneto = false;
  $("#d-naslov").textContent = naslov(d.tipIme, d.polinja.broj, d.originalnoIme);
  $("#d-podnaslov").textContent = `${golemaBukva(d.statusIme)} · OCR ${d.tochnost}% · ${d.strani} стр.`;
  $("#d-pdf").hidden = !d.imaPdf; $("#d-bezpdf").hidden = d.imaPdf;
  $("#d-pdf").src = d.imaPdf ? `api/dokumenti/${id}/pdf` : "about:blank";
  $("#d-prezemi").hidden = !d.imaPdf;
  $("#d-pdf-link").hidden = !d.imaPdf;
  $("#d-pdf-link").href = `api/dokumenti/${id}/pdf`;
  $("#d-prezemi").href = `api/dokumenti/${id}/pdf?prezemi=true`;
  const zab = $("#d-zabeleshka"); zab.hidden = !d.zabeleshka; zab.textContent = golemaBukva(d.zabeleshka);
  for (const [k, v] of Object.entries(d.polinja)) {
    const pole = forma.elements[k];
    if (pole) pole.value = (k === "iznos_vkupno" || k === "ddv") ? (v == null ? "" : mkd.format(v)) : (v ?? "");
  }
  const zaklucen = d.status === "duplikat";
  [...forma.elements].forEach(e => { if (e.name) e.disabled = zaklucen; });
  $("#d-odobri").hidden = d.status !== "za_proverka";
  $("#d-zacuvaj").hidden = zaklucen;
  $("#d-zacuvaj").className = "kopce " + (d.status === "za_proverka" ? "sekundarno" : "");
  $("#d-greshka").hidden = true;
  $("#d-tekst").textContent = d.tekst || "(нема текст)";
  $("#d-meta").textContent = `#${d.id} · ${d.originalnoIme} · обработено ${d.obraboteno} · извор: ${d.izvor}` +
    (d.arhiva ? ` · ${d.arhiva}` : "") + (d.lokalenModel ? " · со локален модел" : "");
  if (!dlg.open) { $("#d-uspeh").hidden = true; dlg.showModal(); }
}
$("#d-original").addEventListener("click", () => { if (sostojba.tekoven?.duplikatOd) otvori(sostojba.tekoven.duplikatOd); });
forma.addEventListener("input", () => { sostojba.izmeneto = true; $("#d-uspeh").hidden = true; });
// без губење на внесеното: прашај пред затворање ако има незачувани промени
dlg.addEventListener("cancel", e => { if (sostojba.izmeneto && !confirm("Имаш незачувани промени. Да се затвори без зачувување?")) e.preventDefault(); });
$(".d-glava").addEventListener("submit", e => { if (sostojba.izmeneto && !confirm("Имаш незачувани промени. Да се затвори без зачувување?")) e.preventDefault(); });
dlg.addEventListener("close", () => { $("#d-pdf").src = "about:blank"; sostojba.izmeneto = false; });

const broj = (s) => { // „25.930,50“ или „25930.50“ -> 25930.5
  s = (s || "").replace(/\s/g, ""); if (!s) return null;
  s = /,\d{1,2}$/.test(s) ? s.replace(/\./g, "").replace(",", ".") : s.replace(/,/g, "");
  const n = Number(s); return Number.isFinite(n) ? n : NaN;
};

forma.addEventListener("submit", async (e) => {
  e.preventDefault();
  const odobri = e.submitter?.value === "odobri";
  const g = $("#d-greshka"), u = $("#d-uspeh"); g.hidden = true; u.hidden = true;
  const polinja = {};
  for (const k of Object.keys(sostojba.tekoven.polinja)) if (forma.elements[k]) polinja[k] = forma.elements[k].value.trim();
  for (const k of ["iznos_vkupno", "ddv"]) {
    polinja[k] = broj(polinja[k]);
    if (Number.isNaN(polinja[k])) {
      g.textContent = `Полето „${k === "ddv" ? "ДДВ" : "Износ вкупно"}“ не е број. Пример: 25.930,50`;
      g.hidden = false; forma.elements[k].focus(); return;
    }
  }
  const kopce = e.submitter; kopce.disabled = true;
  try {
    const d = await api(`api/dokumenti/${sostojba.tekoven.id}`, {
      method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ polinja, odobri }),
    });
    await otvori(d.id);
    u.textContent = odobri ? "Архивирано. Фајлот е преименуван во архивата." : "Зачувано.";
    u.hidden = false;
    osvezi();
  } catch (err) { g.textContent = err.message; g.hidden = false; }
  finally { kopce.disabled = false; }
});

// ---------- старт ----------
(async () => {
  zdravje();
  sostojba.tipovi = await api("api/tipovi");
  for (const s of [$("#tip"), forma.elements.tip]) for (const t of sostojba.tipovi) s.append(el("option", { value: t.kluc }, golemaBukva(t.ime)));
  osvezi(true);
  setInterval(() => { if (!dlg.open && document.visibilityState === "visible") osvezi(); }, 15000);
})();

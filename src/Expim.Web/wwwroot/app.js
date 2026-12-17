'use strict';

const $ = id => document.getElementById(id);
// Весь текст из базы проходит через esc(): название товара вводит пользователь.
const esc = v => String(v).replace(/[&<>"']/g, c => `&#${c.charCodeAt(0)};`);
const rub = v => v.toLocaleString('ru-RU', { minimumFractionDigits: v % 1 ? 2 : 0, maximumFractionDigits: 2 }) + ' ₽';
const pct = v => v === null ? 'нет' : v.toLocaleString('ru-RU') + ' %';
const day = iso => iso.split('-').reverse().join('.');
const neg = v => v < 0 ? ' negative' : '';
const iso = d => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;

let report;
let requestNo = 0;
let live = false;

async function api(url, body) {
  const res = await fetch(url, body === undefined ? {} : {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  });
  if (!res.ok) {
    const data = await res.json().catch(() => null);
    throw new Error(data?.error ?? 'Не удалось выполнить запрос. Проверьте введённые данные.');
  }
  return res.headers.get('content-type')?.includes('json') ? res.json() : null;
}

async function load() {
  const no = ++requestNo;
  const query = new URLSearchParams();
  if ($('from').value) query.set('from', $('from').value);
  if ($('to').value) query.set('to', $('to').value);
  try {
    const data = await api('/api/report?' + query);
    if (no !== requestNo) return; // пришёл ответ на уже устаревший фильтр
    report = data;
    $('error').hidden = true;
    render();
  } catch (e) {
    $('error').textContent = e.message;
    $('error').hidden = false;
  }
}

// columns: [заголовок, функция ячейки (готовый HTML), слева?]
function table(rows, columns, footer) {
  if (!rows.length) return '<p class="empty">За выбранный период данных нет.</p>';
  const cls = c => c[2] ? ' class="l"' : '';
  return `<div class="scroll"><table>
    <thead><tr>${columns.map(c => `<th${cls(c)}>${c[0]}</th>`).join('')}</tr></thead>
    <tbody>${rows.map(r => `<tr>${columns.map(c => `<td${cls(c)}>${c[1](r)}</td>`).join('')}</tr>`).join('')}</tbody>
    ${footer ? `<tfoot><tr>${footer.map((f, i) => `<td${cls(columns[i])}>${f}</td>`).join('')}</tr></tfoot>` : ''}
  </table></div>`;
}

const money = v => `<span class="${neg(v).trim()}">${rub(v)}</span>`;
const bar = (attrs, label, value, max, kind, note) => `<button class="bar-row" ${attrs}>
  <span>${label}</span><span class="track"><span class="fill ${kind}" style="width:${max > 0 ? Math.abs(value) / max * 100 : 0}%"></span></span>
  <span class="value">${money(value)} <small>${note}</small></span></button>`;

function render() {
  const t = report.total;

  $('kpis').innerHTML = [
    ['profit', t.profit < 0 ? 'Убыток' : 'Прибыль', rub(t.profit), t.profit],
    ['revenue', 'Выручка', rub(t.revenue), 0],
    ['expenses', 'Расходы площадок', rub(t.expenses), 0],
    ['margin', 'Маржинальность', pct(t.margin), t.margin ?? 0],
    ['stock', 'Деньги в остатках', rub(report.stockCost), 0],
  ].map(([key, name, value, sign], i) =>
    `<button class="kpi${i ? '' : ' hero'}" data-detail="${key}"><small>${name}</small><b class="${neg(sign).trim()}">${value}</b></button>`).join('');

  $('summary').textContent = summaryText();

  const max = Math.max(t.revenue, t.cogs, t.commission, t.logistics, t.ads, Math.abs(t.profit));
  const share = v => t.revenue ? Math.round(v / t.revenue * 100) + ' %' : '';
  $('breakdown').innerHTML = report.sales.length ? [
    ['revenue', 'Выручка', t.revenue, 'accent'],
    ['cogs', 'Себестоимость', t.cogs, ''],
    ['commission', 'Комиссия', t.commission, ''],
    ['logistics', 'Логистика', t.logistics, ''],
    ['ads', 'Реклама', t.ads, ''],
    ['profit', t.profit < 0 ? 'Убыток' : 'Прибыль', t.profit, t.profit < 0 ? 'bad' : 'accent'],
  ].map(([key, name, value, kind]) => bar(`data-detail="${key}"`, name, value, max, kind, share(value))).join('')
    : '<p class="empty">За выбранный период продаж нет.</p>';

  const stock = report.stock.filter(s => s.quantity > 0);
  $('stockHint').textContent = 'По закупочной цене на ' + ($('to').value ? 'конец ' + day($('to').value) : 'сегодня');
  $('stock').innerHTML = stock.length
    ? stock.map(s => bar('data-detail="stock"', esc(s.product), s.cost, stock[0].cost, 'accent', s.quantity + ' шт.')).join('')
    : '<p class="empty">Остатков нет.</p>';

  const groupColumns = name => [
    [name, r => esc(r.name), true],
    ['Продано, шт.', r => r.quantity], ['Выручка', r => rub(r.revenue)], ['Себестоимость', r => rub(r.cogs)],
    ['Расходы', r => rub(r.expenses)],
    ['Расходы от выручки', r => pct(r.revenue ? Math.round(r.expenses / r.revenue * 1000) / 10 : null)],
    ['Прибыль', r => money(r.profit)], ['Маржа', r => pct(r.margin)],
  ];
  $('products').innerHTML = table(report.byProduct, groupColumns('Товар'));
  $('marketplaces').innerHTML = table(report.byMarketplace, groupColumns('Площадка'));

  $('sales').innerHTML = table(report.sales, [
    ['Дата', s => day(s.date), true], ['Площадка', s => esc(s.marketplace), true], ['Товар', s => esc(s.product), true],
    ['Кол-во', s => s.quantity], ['Цена', s => rub(s.unitPrice)], ['Выручка', s => rub(s.revenue)],
    ['Себестоимость', s => rub(s.cogs)], ['Расходы', s => rub(s.expenses)], ['Прибыль', s => money(s.profit)],
    ['', s => `<button data-sale="${s.id}">Расчёт</button>`],
  ]);
  $('receipts').innerHTML = table(report.receipts, lotColumns);
}

const lotColumns = [
  ['Дата', l => day(l.date), true], ['Товар', l => esc(l.product), true], ['Куплено, шт.', l => l.quantity],
  ['Цена закупки', l => rub(l.unitCost)], ['Сумма', l => rub(l.quantity * l.unitCost)],
  ['Остаток, шт.', l => l.remaining], ['Стоимость остатка', l => rub(l.remainingCost)],
];

function summaryText() {
  const t = report.total;
  if (!report.sales.length) return 'За выбранный период продаж нет.';
  const best = report.byProduct[0];
  const worst = report.byProduct.filter(p => p.profit < 0);
  const [name, amount] = [['комиссия', t.commission], ['логистика', t.logistics], ['реклама', t.ads]]
    .sort((a, b) => b[1] - a[1])[0];
  return `${t.profit < 0 ? 'Убыток' : 'Заработали'} ${rub(Math.abs(t.profit))}. `
    + (best.profit > 0 ? `Больше всего прибыли принёс «${best.name}»: ${rub(best.profit)}. ` : '')
    + (worst.length ? `В убытке: ${worst.map(p => p.name).join(', ')}. ` : '')
    + (amount > 0 ? `Самый большой расход площадок: ${name}, ${rub(amount)}.` : '');
}

// ---------- детализация ----------

function openDetail(title, html) {
  $('detailTitle').textContent = title;
  $('detailBody').innerHTML = html;
  $('detail').showModal();
}

const base = [
  ['Дата', s => day(s.date), true], ['Площадка', s => esc(s.marketplace), true],
  ['Товар', s => esc(s.product), true], ['Кол-во', s => s.quantity],
];

function showMetric(key) {
  const t = report.total;
  if (key === 'stock') {
    // Отчёт отдаёт поступления только за период, поэтому для остатков берём все партии до его конца.
    const query = $('to').value ? '?to=' + $('to').value : '';
    return api('/api/report' + query).then(r => openDetail('Деньги в остатках',
      `<p class="formula">Остаток партии × цена закупки = <b>${rub(r.stockCost)}</b></p>`
      + table(r.receipts.filter(l => l.remaining > 0), lotColumns)))
      .catch(e => openDetail('Ошибка', `<p class="error">${esc(e.message)}</p>`));
  }
  const full = [...base, ['Выручка', s => rub(s.revenue)], ['Себестоимость', s => rub(s.cogs)],
    ['Расходы', s => rub(s.expenses)], ['Прибыль', s => money(s.profit)]];
  const fullFooter = ['Итого', '', '', t.quantity, rub(t.revenue), rub(t.cogs), rub(t.expenses), money(t.profit)];
  const single = (title, field) => [title, `Сумма по продажам = <b>${rub(t[field])}</b>`,
    [...base, [title, s => rub(s[field])]], ['Итого', '', '', t.quantity, rub(t[field])]];

  const [title, formula, columns, footer] = {
    profit: ['Прибыль', `${rub(t.revenue)} − ${rub(t.cogs)} − ${rub(t.expenses)} = <b>${rub(t.profit)}</b><br><small>выручка − себестоимость − расходы</small>`, full, fullFooter],
    margin: ['Маржинальность', `${rub(t.profit)} ÷ ${rub(t.revenue)} = <b>${pct(t.margin)}</b><br><small>прибыль ÷ выручка</small>`, full, fullFooter],
    revenue: single('Выручка', 'revenue'),
    cogs: single('Себестоимость', 'cogs'),
    commission: single('Комиссия', 'commission'),
    logistics: single('Логистика', 'logistics'),
    ads: single('Реклама', 'ads'),
    expenses: ['Расходы площадок', `${rub(t.commission)} + ${rub(t.logistics)} + ${rub(t.ads)} = <b>${rub(t.expenses)}</b><br><small>комиссия + логистика + реклама</small>`,
      [...base, ['Комиссия', s => rub(s.commission)], ['Логистика', s => rub(s.logistics)], ['Реклама', s => rub(s.ads)], ['Всего', s => rub(s.expenses)]],
      ['Итого', '', '', t.quantity, rub(t.commission), rub(t.logistics), rub(t.ads), rub(t.expenses)]],
  }[key];
  openDetail(title, `<p class="formula">${formula}</p>` + table(report.sales, columns, footer));
}

function showSale(id) {
  const s = report.sales.find(x => x.id === id);
  openDetail(`${s.product}, ${s.marketplace}, ${day(s.date)}`,
    `<p class="formula">${rub(s.revenue)} − ${rub(s.cogs)} − ${rub(s.expenses)} = <b>${rub(s.profit)}</b><br>
      <small>выручка − себестоимость − расходы (комиссия ${rub(s.commission)}, логистика ${rub(s.logistics)}, реклама ${rub(s.ads)})</small></p>
     <h2>Себестоимость по FIFO</h2>`
    + table(s.costParts, [
      ['Партия от', p => day(p.receiptDate), true], ['Списано, шт.', p => p.quantity],
      ['Цена закупки', p => rub(p.unitCost)], ['Сумма', p => rub(p.amount)],
    ], ['Итого', s.quantity, '', rub(s.cogs)]));
}

// ---------- загрузка с площадок ----------

async function runSync() {
  const now = new Date();
  // Учебные данные лежат в декабре 2026, настоящие: за выбранный период или последние 45 дней.
  const from = !live ? '2026-12-01' : $('from').value || iso(new Date(now.getFullYear(), now.getMonth(), now.getDate() - 45));
  const to = !live ? '2026-12-31' : $('to').value || iso(now);
  const button = $('sync');
  button.disabled = true;
  button.textContent = 'Загружаю…';
  try {
    const results = await api('/api/sync', { from, to });
    const products = await api('/api/products');
    $('detail').close();
    openDetail('Загрузка с площадок', `<p class="hint">${live ? '' : 'Имитация: данные вымышленные. '}Период: ${day(from)} – ${day(to)}</p>`
      + results.map(r => syncHtml(r, products)).join(''));
    await load();
  } catch (e) {
    openDetail('Загрузка с площадок', `<p class="error">${esc(e.message)}</p>`);
  } finally {
    button.disabled = false;
    button.textContent = 'Загрузить с площадок';
  }
}

function syncHtml(r, products) {
  const head = `<h2>${esc(r.marketplace)}</h2>`;
  if (r.error) return `<div class="sync">${head}<p class="error">${esc(r.error)}</p></div>`;
  const i = r.import;
  return `<div class="sync">${head}
    <p>Новых: <b>${i.added}</b>, исправлено: <b>${i.updated}</b>, без изменений: <b>${i.unchanged}</b></p>
    ${i.problems.map(p => `<p class="error">${esc(p)}</p>`).join('')}
    ${r.warnings.map(x => `<p class="hint">Внимание: ${esc(x)}</p>`).join('')}
    ${i.unmatched.map(u => `<form class="match" data-marketplace="${esc(r.marketplace)}" data-card="${esc(u.externalId)}">
      <span>Неизвестная карточка: <b>${esc(u.name)}</b> (${esc(u.externalId)})</span>
      <select aria-label="Товар">${products.map(p => `<option>${esc(p)}</option>`).join('')}</select>
      <button>Связать с товаром</button></form>`).join('')}</div>`;
}

$('detailBody').addEventListener('submit', async e => {
  e.preventDefault();
  const f = e.target;
  try {
    await api('/api/listings', { marketplace: f.dataset.marketplace, externalId: f.dataset.card, product: f.querySelector('select').value });
    await runSync(); // карточка известна: загружаем её продажи
  } catch (err) {
    f.insertAdjacentHTML('afterend', `<p class="error">${esc(err.message)}</p>`);
  }
});

// ---------- период ----------

function setPreset(name) {
  const now = new Date();
  const shift = n => iso(new Date(now.getFullYear(), now.getMonth(), now.getDate() - n));
  [$('from').value, $('to').value] = {
    all: ['', ''],
    yesterday: [shift(1), shift(1)],
    week: [shift(6), shift(0)],
    month: [iso(new Date(now.getFullYear(), now.getMonth(), 1)), shift(0)],
  }[name];
  markPreset(name);
  load();
}
const markPreset = name => document.querySelectorAll('[data-preset]')
  .forEach(b => b.setAttribute('aria-pressed', b.dataset.preset === name));

// ---------- формы ----------

async function openForm(dialogId, formId) {
  const products = await api('/api/products').catch(() => []);
  $('productList').innerHTML = products.map(p => `<option value="${esc(p)}">`).join('');
  $('productSelect').innerHTML = products.map(p => `<option>${esc(p)}</option>`).join('');
  const form = $(formId);
  form.reset();
  form.elements.date.value = iso(new Date());
  form.querySelector('.error').hidden = true;
  $(dialogId).showModal();
}

function bindForm(formId, dialogId, url, numbers) {
  $(formId).addEventListener('submit', async e => {
    e.preventDefault();
    const form = e.target;
    const button = form.querySelector('button.primary');
    const error = form.querySelector('.error');
    const data = Object.fromEntries(new FormData(form));
    for (const n of numbers) data[n] = Number(data[n]);
    button.disabled = true; // двойной клик не создаст две операции
    try {
      await api(url, data);
      $(dialogId).close();
      await load();
    } catch (err) {
      error.textContent = err.message;
      error.hidden = false;
    } finally {
      button.disabled = false;
    }
  });
}

bindForm('receiptForm', 'receiptDialog', '/api/receipts', ['quantity', 'unitCost']);
bindForm('saleForm', 'saleDialog', '/api/sales', ['quantity', 'unitPrice', 'commission', 'logistics', 'ads']);
$('addReceipt').onclick = () => openForm('receiptDialog', 'receiptForm');
$('addSale').onclick = () => openForm('saleDialog', 'saleForm');
$('sync').onclick = runSync;
$('from').onchange = $('to').onchange = () => { markPreset(''); load(); };
$('reset').onclick = async () => {
  if (!confirm('Удалить добавленные операции и вернуть исходные данные?')) return;
  await api('/api/demo/reset', {});
  setPreset('all');
};
document.addEventListener('click', e => {
  const b = e.target.closest('button');
  if (!b) return;
  if (b.dataset.preset) setPreset(b.dataset.preset);
  if (b.dataset.detail) showMetric(b.dataset.detail);
  if (b.dataset.sale) showSale(Number(b.dataset.sale));
  if (b.classList.contains('close')) b.closest('dialog').close();
});

api('/api/info').then(info => {
  live = info.live;
  $('mode').textContent = live ? 'Данные площадок.' : 'Прототип на тестовых данных.';
  $('reset').hidden = live;
});

setPreset('all');

const byId = id => document.getElementById(id);
const pick = byId('pick');
const threshold = byId('threshold');
const photo = byId('sample');
const overlay = byId('overlay');
const heat = byId('heat');
document.querySelectorAll('.report meter').forEach(meter => {
  i18n.bind(meter.closest('tr').lastElementChild, () => i18n.number(meter.value, 2));
});
i18n.bind('explain', () => i18n.t('loading'));

function renderGrid(grid) {
  // Each pixel represents one patch center, 24 pixels apart on the 512 px input.
  const context = overlay.getContext('2d');
  context.clearRect(0, 0, overlay.width, overlay.height);
  grid.forEach((value, index) => {
    const intensity = value / 255;
    context.fillStyle = 'rgba(255,25,74,' +
      Math.max(0, Math.min(0.96, (intensity - 0.20) * 2)) + ')';
    context.fillRect(index % overlay.width, Math.floor(index / overlay.width), 1, 1);
  });
}

function showCount(id, count, total) {
  const denominator = document.createElement('small');
  denominator.textContent = ' / ' + total;
  byId(id).replaceChildren(String(count), denominator);
}

function start(samples) {
  const good = samples.filter(item => item.category === 'good');
  const defective = samples.filter(item => item.category !== 'good');
  pick.replaceChildren();
  const counts = {};
  samples.forEach(({ category }, index) => {
    counts[category] = (counts[category] || 0) + 1;
    const number = String(counts[category]).padStart(2, '0');
    const option = new Option('', index);
    i18n.bind(option, () => i18n.t(category) + ' ' + number);
    pick.add(option);
  });
  pick.selectedIndex = samples.findIndex(item => item.category === 'scratch');

  function evaluate() {
    const limit = threshold.valueAsNumber;
    const item = samples[pick.selectedIndex];
    const reject = item.score >= limit;
    i18n.bind('limit', () => i18n.number(limit, 3));
    i18n.bind('score', () => i18n.number(item.score, 5));
    byId('decision').textContent = reject ? 'NG' : 'OK';
    byId('decision').className = reject ? 'reject' : 'pass';
    showCount('fp', good.filter(sample => sample.score >= limit).length, good.length);
    showCount('fn', defective.filter(sample => sample.score < limit).length, defective.length);
    const result = item.category === 'good'
      ? (reject ? 'falseReject' : 'passed')
      : (reject ? 'detected' : 'missed');
    i18n.bind('explain', () => i18n.t(result) + ' ' + i18n.t('explain', { count: samples.length }));
  }

  function describeSample() {
    photo.alt = 'MVTec AD Metal Nut, ' + pick.selectedOptions[0].text;
  }
  document.addEventListener('localechange', describeSample);

  function selectSample() {
    const item = samples[pick.selectedIndex];
    describeSample();
    overlay.hidden = true;
    photo.src = 'datasets/mvtec_metal_nut/test_' + item.category + '/' + item.file;
    renderGrid(item.grid);
    evaluate();
  }

  photo.onload = () => { overlay.hidden = heat.getAttribute('aria-pressed') !== 'true'; };
  photo.onerror = () => i18n.bind('explain', () => i18n.t('imageError'));
  heat.onclick = () => {
    const show = heat.getAttribute('aria-pressed') !== 'true';
    heat.setAttribute('aria-pressed', String(show));
    overlay.hidden = !show || !photo.naturalWidth;
  };
  for (const [id, step] of [['prev', -1], ['next', 1]]) {
    byId(id).onclick = () => {
      pick.selectedIndex = (pick.selectedIndex + step + samples.length) % samples.length;
      selectSample();
    };
  }
  threshold.oninput = evaluate;
  pick.onchange = selectSample;
  selectSample();
  for (const element of [pick, threshold, heat, byId('prev'), byId('next')]) element.disabled = false;
}

fetch('docs/inspection-scores.json')
  .then(response => {
    if (!response.ok) throw new Error('Score request failed: ' + response.status);
    return response.json();
  })
  .then(start)
  .catch(error => {
    console.error(error);
    i18n.bind('explain', () => i18n.t('scoreError'));
  });

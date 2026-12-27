import {voltageGraphGeometry, voltageRangeStart} from './voltage-history.js';

const svgNamespace = 'http://www.w3.org/2000/svg';

function svgElement(tag, attributes, label) {
  const element = document.createElementNS(svgNamespace, tag);
  for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
  if (label !== undefined) element.textContent = label;
  return element;
}

export function createVoltageViewer() {
  const dialog = document.getElementById('monitor-voltage-dialog');
  const title = document.getElementById('monitor-voltage-title');
  const summary = document.getElementById('monitor-voltage-summary');
  const range = document.getElementById('monitor-voltage-range');
  const plot = document.getElementById('monitor-voltage-plot');
  let active, lastDrawn;

  function draw() {
    if (!dialog.open || !active) return;
    const {voltage, interval} = active;
    const width = plot.clientWidth, height = plot.clientHeight;
    if (width < 120 || height < 100) return;
    if (lastDrawn && lastDrawn.voltage === voltage && lastDrawn.interval === interval && lastDrawn.range === range.value &&
        lastDrawn.width === width && lastDrawn.height === height) return;
    lastDrawn = {voltage, interval, range: range.value, width, height};
    const now = Date.now(), start = voltageRangeStart(range.value, now);
    const graph = voltageGraphGeometry(voltage, now, Math.max(3600000, interval * 120000 + 60000), start);
    plot.replaceChildren();
    const latest = graph.points.at(-1);
    if (!latest) {
      summary.textContent = '';
      const empty = document.createElement('p');
      empty.className = 'monitor-voltage-empty';
      empty.textContent = 'No voltage readings in this period.';
      plot.append(empty);
      return;
    }
    summary.textContent = `${latest.volts.toFixed(2)} V at ${new Date(latest.time).toLocaleString()} · ${graph.points.length} ${graph.points.length === 1 ? 'reading' : 'readings'}`;

    const svg = svgElement('svg', {
      viewBox: `0 0 ${width} ${height}`, role: 'img',
      'aria-label': `Device voltage in volts over ${range.selectedOptions[0].textContent}`
    });
    const left = 58, right = width - 24, top = 25, bottom = height - 42;
    const x = point => left + (right - left) * (point.time - start) / (now - start);
    const y = volts => top + (bottom - top) * (graph.max - volts) / (graph.max - graph.min);
    for (let index = 0; index <= 4; index++) {
      const volts = graph.max - (graph.max - graph.min) * index / 4;
      svg.append(svgElement('line', {x1: left, x2: right, y1: y(volts), y2: y(volts), class: 'monitor-voltage-grid'}));
      svg.append(svgElement('text', {x: left - 8, y: y(volts) + 4, 'text-anchor': 'end'}, `${volts.toFixed(2)} V`));
    }
    const steps = width < 560 ? 2 : 4;
    const format = new Intl.DateTimeFormat(undefined, range.value === '1'
      ? {month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit'}
      : {month: 'short', day: 'numeric'});
    for (let index = 0; index <= steps; index++) {
      const time = start + (now - start) * index / steps;
      const position = x({time});
      svg.append(svgElement('line', {x1: position, x2: position, y1: top, y2: bottom, class: 'monitor-voltage-grid'}));
      svg.append(svgElement('text', {x: position, y: bottom + 24,
        'text-anchor': index === 0 ? 'start' : index === steps ? 'end' : 'middle'}, format.format(time)));
    }
    if (graph.points.length > 1) {
      const points = graph.points.map(point => `${x(point)} ${y(point.volts)}`);
      svg.append(svgElement('path', {d: `M${points.join(' L')}`, class: 'monitor-voltage-line'}));
    }
    for (const point of graph.points) {
      const dot = svgElement('circle', {cx: x(point), cy: y(point.volts), r: 4,
        ...(graph.points.length === 1 ? {class: 'monitor-voltage-dot'} : {fill: 'transparent'})});
      dot.append(svgElement('title', {}, `${new Date(point.time).toLocaleString()} · ${point.volts.toFixed(2)} V`));
      svg.append(dot);
    }
    plot.append(svg);
  }

  new ResizeObserver(draw).observe(plot);
  range.addEventListener('change', draw);
  dialog.addEventListener('close', () => { active = null; lastDrawn = null; });

  return {
    open(entry, name) {
      active = entry;
      lastDrawn = null;
      title.textContent = `${name} · Device voltage`;
      dialog.showModal();
      draw();
    },
    update(entries) {
      if (!dialog.open) return;
      if (!entries.includes(active)) dialog.close();
      else draw();
    }
  };
}

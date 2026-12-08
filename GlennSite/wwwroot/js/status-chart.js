// Live monitoring panel for "How this site is built".
// Fetches /api/status (response times from Azure availability tests, plus 30-day uptime) and
// draws a small line chart as plain SVG. No chart library, no third-party requests.
(function () {
  var root = document.querySelector('[data-status-chart]');
  if (!root) return;

  var SVG_NS = 'http://www.w3.org/2000/svg';

  // One fixed color per region, so a region keeps its color even if another one has no data.
  // Validated as a set against the dark card surface (contrast and color-vision separation).
  var REGION_ORDER = ['West US', 'East US', 'West Europe', 'Southeast Asia', 'Australia East'];
  var REGION_COLORS = ['#338ced', '#e76624', '#00a888', '#d28e05', '#e24d8b'];

  var plot = root.querySelector('.status-plot');
  var legend = root.querySelector('.status-legend');
  var message = root.querySelector('.status-message');
  var tooltip = root.querySelector('.status-tooltip');
  var uptimeEl = root.querySelector('[data-uptime]');
  var medianEl = root.querySelector('[data-median]');
  var tableBody = root.querySelector('.status-table tbody');
  var updatedEl = root.querySelector('[data-updated]');
  var details = root.querySelector('.status-details');
  var chartSkeleton = root.querySelector('.status-skeleton-chart');

  var data = null;

  function el(name, attrs, parent) {
    var node = document.createElementNS(SVG_NS, name);
    for (var key in attrs) node.setAttribute(key, attrs[key]);
    if (parent) parent.appendChild(node);
    return node;
  }

  function colorFor(name) {
    var i = REGION_ORDER.indexOf(name);
    return i >= 0 ? REGION_COLORS[i] : '#a3b3c2';
  }

  function formatMs(ms) {
    return ms >= 1000 ? (ms / 1000).toFixed(1) + ' s' : Math.round(ms) + ' ms';
  }

  function formatTime(date) {
    return date.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
  }

  function median(values) {
    if (!values.length) return null;
    var sorted = values.slice().sort(function (a, b) { return a - b; });
    var mid = Math.floor(sorted.length / 2);
    return sorted.length % 2 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
  }

  // A "nice" axis maximum and step: 1, 2 or 5 times a power of ten.
  function niceScale(max) {
    if (max <= 0) max = 100;
    var rough = max / 4;
    var power = Math.pow(10, Math.floor(Math.log10(rough)));
    var step = [1, 2, 5, 10].map(function (m) { return m * power; })
      .filter(function (s) { return s >= rough; })[0];
    return { max: Math.ceil(max / step) * step, step: step };
  }

  function showMessage(text) {
    message.textContent = text;
    message.hidden = false;
    plot.hidden = true;
  }

  // The page starts in a loading state (spinner, "Loading live results", shimmering placeholders)
  // so a slow first answer doesn't look like missing data. This ends it, whatever the outcome.
  function endLoading() {
    message.classList.remove('status-loading');
    if (chartSkeleton) chartSkeleton.hidden = true;
  }

  // ---------- Summary tiles, legend and table ----------
  function renderSummary() {
    uptimeEl.textContent = data.uptime30DaysPercent == null
      ? '—' : data.uptime30DaysPercent.toFixed(2) + '%';

    var all = [];
    data.regions.forEach(function (r) {
      r.points.forEach(function (p) { all.push(p.avgMs); });
    });
    var med = median(all);
    medianEl.textContent = med == null ? '—' : formatMs(med);

    legend.innerHTML = '';
    tableBody.innerHTML = '';
    data.regions.forEach(function (r) {
      var item = document.createElement('li');
      var swatch = document.createElement('span');
      swatch.className = 'swatch';
      swatch.style.background = colorFor(r.name);
      item.appendChild(swatch);
      item.appendChild(document.createTextNode(r.name));
      legend.appendChild(item);

      var values = r.points.map(function (p) { return p.avgMs; });
      var latest = r.points.length ? r.points[r.points.length - 1] : null;
      var row = document.createElement('tr');
      [r.name,
       latest ? formatMs(latest.avgMs) : '—',
       values.length ? formatMs(median(values)) : '—',
       values.length ? formatMs(Math.max.apply(null, values)) : '—'
      ].forEach(function (text, i) {
        var cell = document.createElement(i === 0 ? 'th' : 'td');
        if (i === 0) cell.scope = 'row';
        cell.textContent = text;
        row.appendChild(cell);
      });
      tableBody.appendChild(row);
    });

    updatedEl.textContent = formatTime(new Date(data.generatedAt));
  }

  // ---------- The chart ----------
  function renderChart() {
    var width = Math.max(plot.clientWidth, 280);
    var height = width < 560 ? 220 : 280;
    var pad = { top: 12, right: 16, bottom: 28, left: 56 };
    var innerW = width - pad.left - pad.right;
    var innerH = height - pad.top - pad.bottom;

    var end = new Date(data.generatedAt).getTime();
    var start = end - data.windowHours * 3600 * 1000;
    var maxMs = 0;
    data.regions.forEach(function (r) {
      r.points.forEach(function (p) { if (p.avgMs > maxMs) maxMs = p.avgMs; });
    });
    var scale = niceScale(maxMs);

    function x(t) { return pad.left + (t - start) / (end - start) * innerW; }
    function y(ms) { return pad.top + innerH - ms / scale.max * innerH; }

    plot.innerHTML = '';
    var svg = el('svg', {
      width: width, height: height, viewBox: '0 0 ' + width + ' ' + height,
      role: 'img',
      'aria-label': 'Line chart of average response time by test region over the last '
        + data.windowHours + ' hours. The table below lists the same numbers.'
    }, plot);

    // Recessive horizontal gridlines with value labels.
    for (var v = 0; v <= scale.max; v += scale.step) {
      el('line', { class: 'grid', x1: pad.left, x2: width - pad.right, y1: y(v), y2: y(v) }, svg);
      var label = el('text', { class: 'axis', x: pad.left - 8, y: y(v) + 4, 'text-anchor': 'end' }, svg);
      label.textContent = formatMs(v);
    }

    // Time labels every 6 hours (12 on narrow screens), in the visitor's own time zone.
    var labelHours = innerW < 420 ? 12 : 6;
    for (var h = 0; h <= data.windowHours; h += labelHours) {
      var t = start + h * 3600 * 1000;
      var tl = el('text', {
        class: 'axis', x: x(t), y: height - 8,
        'text-anchor': h === 0 ? 'start' : h === data.windowHours ? 'end' : 'middle'
      }, svg);
      tl.textContent = h === data.windowHours ? 'now' : formatTime(new Date(t));
    }

    // One 2px line per region.
    data.regions.forEach(function (r) {
      if (!r.points.length) return;
      var d = r.points.map(function (p, i) {
        return (i ? 'L' : 'M') + x(new Date(p.time).getTime()).toFixed(1) + ' ' + y(p.avgMs).toFixed(1);
      }).join(' ');
      el('path', { class: 'series', d: d, stroke: colorFor(r.name) }, svg);
    });

    // Hover and keyboard layer: a crosshair that snaps to the nearest time bucket.
    var times = [];
    data.regions.forEach(function (r) {
      r.points.forEach(function (p) {
        var ms = new Date(p.time).getTime();
        if (times.indexOf(ms) < 0) times.push(ms);
      });
    });
    times.sort(function (a, b) { return a - b; });
    if (!times.length) return;

    var crosshair = el('line', { class: 'crosshair', y1: pad.top, y2: pad.top + innerH, visibility: 'hidden' }, svg);
    var dots = el('g', {}, svg);
    var current = -1;

    function show(index) {
      current = index;
      var t = times[index];
      var cx = x(t);
      crosshair.setAttribute('x1', cx);
      crosshair.setAttribute('x2', cx);
      crosshair.setAttribute('visibility', 'visible');
      dots.innerHTML = '';

      var rows = [];
      data.regions.forEach(function (r) {
        var p = r.points.filter(function (q) { return new Date(q.time).getTime() === t; })[0];
        if (!p) return;
        el('circle', { class: 'dot', cx: cx, cy: y(p.avgMs), r: 4, fill: colorFor(r.name) }, dots);
        rows.push({ name: r.name, ms: p.avgMs });
      });
      rows.sort(function (a, b) { return b.ms - a.ms; });

      tooltip.innerHTML = '';
      var title = document.createElement('strong');
      title.textContent = formatTime(new Date(t));
      tooltip.appendChild(title);
      rows.forEach(function (row) {
        var line = document.createElement('div');
        var sw = document.createElement('span');
        sw.className = 'swatch';
        sw.style.background = colorFor(row.name);
        line.appendChild(sw);
        line.appendChild(document.createTextNode(row.name + ': ' + formatMs(row.ms)));
        tooltip.appendChild(line);
      });
      tooltip.hidden = false;
      var left = cx + 14;
      if (left + tooltip.offsetWidth > width) left = cx - 14 - tooltip.offsetWidth;
      left = Math.max(0, Math.min(left, width - tooltip.offsetWidth));
      tooltip.style.left = left + 'px';
      tooltip.style.top = pad.top + 'px';
    }

    function hide() {
      crosshair.setAttribute('visibility', 'hidden');
      dots.innerHTML = '';
      tooltip.hidden = true;
      current = -1;
    }

    function nearest(clientX) {
      var px = clientX - svg.getBoundingClientRect().left;
      var best = 0;
      for (var i = 1; i < times.length; i++) {
        if (Math.abs(x(times[i]) - px) < Math.abs(x(times[best]) - px)) best = i;
      }
      return best;
    }

    svg.addEventListener('pointermove', function (e) { show(nearest(e.clientX)); });
    svg.addEventListener('pointerleave', hide);
    plot.onkeydown = function (e) {
      if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
        var step = e.key === 'ArrowLeft' ? -1 : 1;
        var next = current < 0 ? times.length - 1 : Math.min(times.length - 1, Math.max(0, current + step));
        show(next);
        e.preventDefault();
      } else if (e.key === 'Escape') {
        hide();
      }
    };
    plot.onblur = hide;
  }

  function render() {
    if (!data) return;
    if (!data.regions.length) {
      renderSummary();
      if (details) details.hidden = true;
      showMessage('No availability results in the last 24 hours. Azure runs these checks against the '
        + 'production site only, and new results appear a few minutes after each check.');
      return;
    }
    if (details) details.hidden = false;
    message.hidden = true;
    plot.hidden = false;
    renderSummary();
    renderChart();
  }

  // Ask our own server for the numbers. Any problem (network, 503, bad JSON) shows one message.
  async function load() {
    try {
      var response = await fetch('/api/status');
      if (!response.ok) throw new Error('HTTP ' + response.status);
      data = await response.json();
      endLoading();
      render();
    } catch (e) {
      endLoading();
      uptimeEl.textContent = '—';
      medianEl.textContent = '—';
      updatedEl.textContent = '—';
      showMessage('Monitoring data is unavailable right now. Please check back later.');
    }
  }

  load();

  var resizeTimer = null;
  window.addEventListener('resize', function () {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(render, 150);
  });
})();

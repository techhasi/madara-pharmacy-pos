// Phone pages. Plain ES5 for old phones. Everything from the server is shown with textContent, never as markup.
// The sign-in token is kept in this tab only and sent in a header, so no other site can use it and it is never in a URL.
(function () {
  'use strict';

  var token = null, user = null, current = null, busy = false, listing = 0;

  function $(id) { return document.getElementById(id); }

  function station() {
    var s = localStorage.getItem('madara-station');
    if (!s) {
      var id = Math.floor(Math.random() * 1e9).toString(36);
      s = 'phone-' + id + Date.now().toString(36).slice(-4);
      localStorage.setItem('madara-station', s);
    }
    return s;
  }

  function api(method, path, body, done, failed) {
    var x = new XMLHttpRequest();
    x.open(method, '/api/v1/' + path);
    x.setRequestHeader('X-Station', station());
    if (token) x.setRequestHeader('Authorization', 'Bearer ' + token);
    if (body) x.setRequestHeader('Content-Type', 'application/json');
    x.timeout = 15000;
    function finished() {
      busy = false;
      var data = null;
      try { data = JSON.parse(x.responseText); } catch (e) { data = null; }
      if (x.status >= 200 && x.status < 300) { say(''); done(data); return; }
      if (x.status === 401 && token) { signOut(); say('Your session has ended. Log in again.'); return; }
      if (x.status === 0) say(method === 'GET' ? 'Cannot reach the shop computer.' : 'No answer. Check whether it was saved before trying again.');
      else say(data && data.error === 'bad credentials' ? 'Wrong username or PIN.'
        : data && data.error ? data.error : 'Something went wrong (' + x.status + ').');
      if (failed) failed(data || {});
    }
    x.onload = x.onerror = x.ontimeout = finished;
    busy = true;
    x.send(body ? JSON.stringify(body) : null);
  }

  function say(text, good) {
    var m = $('message');
    m.textContent = text;
    m.className = good ? 'good' : '';
    m.hidden = !text;
    if (text) window.scrollTo(0, 0);
  }

  function el(tag, text, cls) {
    var e = document.createElement(tag);
    if (text !== undefined && text !== null) e.textContent = text;
    if (cls) e.className = cls;
    return e;
  }

  function clear(e) { while (e.firstChild) e.removeChild(e.firstChild); }

  function show(id) {
    var all = ['login', 'counts', 'count', 'dash'];
    for (var i = 0; i < all.length; i++) $(all[i]).hidden = all[i] !== id;
    $('tab-count').className = id === 'counts' || id === 'count' ? 'current' : '';
    $('tab-dash').className = id === 'dash' ? 'current' : '';
  }

  function has(role) { return user && (user.roles || [user.role]).indexOf(role) >= 0; }
  function mayCount() { return has('owner') || has('preparer') || has('pharmacist') || !!user.can_manage_stock; }

  // ── sign in ──
  function signOut() {
    token = user = current = null;
    sessionStorage.removeItem('madara-token');
    sessionStorage.removeItem('madara-user');
    $('tabs').hidden = $('logout').hidden = true;
    $('pin').value = '';
    clear($('count-list'));
    clear($('batch-list'));
    clear($('dash-body'));
    show('login');
  }

  function signedIn() {
    $('logout').hidden = false;
    $('tabs').hidden = !has('owner') || !mayCount();
    $('tab-dash').hidden = !has('owner');
    if (mayCount()) openCounts();
    else show(null);
  }

  $('login').onsubmit = function (e) {
    e.preventDefault();
    if (busy) return;
    api('POST', 'auth/login', { username: $('username').value.trim(), pin: $('pin').value, station: station() }, function (r) {
      token = r.token;
      user = r.user;
      sessionStorage.setItem('madara-token', token);
      sessionStorage.setItem('madara-user', JSON.stringify(user));
      $('pin').value = '';
      signedIn();
      if (!mayCount() && !has('owner')) say('There is nothing for your role on the phone.');
    });
    $('pin').value = '';
  };

  $('logout').onclick = function () {
    api('POST', 'auth/logout', {}, function () { });
    signOut();
  };

  // ── counts ──
  function openCounts() {
    current = null;
    listing++;
    show('counts');
    api('GET', 'stock-counts', null, function (r) {
      var list = $('count-list'), open = 0;
      clear(list);
      r.counts.forEach(function (c) {
        if (c.status !== 'open') return;
        open++;
        var card = el('div', null, 'card');
        card.appendChild(el('div', c.name, 'title'));
        card.appendChild(el('div', scopeText(c) + ' - ' + c.counted + ' batch(es) counted', 'muted'));
        var b = el('button', 'Count');
        b.type = 'button';
        b.onclick = function () { openCount(c); };
        card.appendChild(b);
        list.appendChild(card);
      });
      if (!open) list.appendChild(el('p', 'No count is open. Start one below.', 'muted'));
      api('GET', 'stock-counts/options', null, fillOptions);
    });
  }

  function scopeText(c) {
    return c.scope === 'rack' ? 'Rack ' + c.rack : c.scope === 'supplier' ? 'Supplier ' + c.supplier_name : 'Everything';
  }

  function option(select, value, text) {
    var o = el('option', text);
    o.value = value;
    select.appendChild(o);
  }

  function fillOptions(r) {
    clear($('count-rack'));
    clear($('count-supplier'));
    r.racks.forEach(function (x) { option($('count-rack'), x, x); });
    r.suppliers.forEach(function (x) { option($('count-supplier'), x.id, x.name); });
  }

  $('count-scope').onchange = function () {
    $('count-rack').hidden = this.value !== 'rack';
    $('count-supplier').hidden = this.value !== 'supplier';
  };

  $('new-count').onsubmit = function (e) {
    e.preventDefault();
    if (busy) return;
    var scope = $('count-scope').value, name = $('count-name').value.trim();
    if (!name) { say('Give the count a name.'); return; }
    api('POST', 'stock-counts', {
      name: name, scope: scope, rack: scope === 'rack' ? $('count-rack').value : null,
      supplier_id: scope === 'supplier' && $('count-supplier').value ? Number($('count-supplier').value) : null
    }, function (c) {
      $('count-name').value = '';
      openCount(c);
    });
  };

  function openCount(c) {
    current = c;
    show('count');
    $('count-title').textContent = c.name + ' (' + scopeText(c) + ')';
    $('q').value = '';
    clear($('batch-list'));
    loadBatches();
  }

  function loadBatches(after) {
    var path = 'stock-counts/' + current.id + '/batches?q=' + encodeURIComponent($('q').value.trim()) +
      '&uncounted=' + $('uncounted').checked;
    var asked = ++listing;
    api('GET', path, null, function (r) {
      // an answer that arrives after another count or search was opened is dropped
      if (asked !== listing) return;
      var list = $('batch-list');
      clear(list);
      r.batches.forEach(function (b) { list.appendChild(batchCard(b)); });
      $('count-total').textContent = r.total === 0 ? 'Nothing to show. Search for an item, or note it below.'
        : r.total > r.batches.length ? 'First ' + r.batches.length + ' of ' + r.total + '. Search to find the rest.' : r.total + ' batch(es).';
      if (after) after();
    });
  }

  function batchCard(b) {
    var card = el('div', null, b.counted_qty === undefined || b.counted_qty === null ? 'card' : 'card done');
    card.appendChild(el('div', b.name, 'title'));
    card.appendChild(el('div', b.code + (b.rack ? ' - rack ' + b.rack : '') + ' - batch ' + b.batch_no + ' - exp ' + b.expiry_date, 'muted'));
    if (b.posted) {
      card.appendChild(el('div', 'Posted: ' + b.counted_qty, 'muted'));
      return card;
    }
    var row = el('form', null, 'entry');
    var input = el('input');
    input.type = 'text';
    input.setAttribute('inputmode', 'numeric');
    input.setAttribute('maxlength', '7');
    input.setAttribute('aria-label', 'Counted quantity of ' + b.name + ' batch ' + b.batch_no);
    input.value = b.counted_qty === undefined || b.counted_qty === null ? '' : b.counted_qty;
    var save = el('button', 'Save');
    save.type = 'submit';
    row.appendChild(input);
    row.appendChild(save);
    row.onsubmit = function (e) {
      e.preventDefault();
      if (busy) return;
      var text = input.value.trim();
      if (text !== '' && !/^\d{1,7}$/.test(text)) { say('Enter the quantity in whole units.'); return; }
      api('PUT', 'stock-counts/' + current.id + '/lines',
        { lines: [{ batch_id: b.batch_id, counted_qty: text === '' ? null : Number(text), seen: b.seen }] },
        function () {
          card.className = text === '' ? 'card' : 'card done';
          say(text === '' ? 'Figure removed.' : 'Saved ' + text + ' for ' + b.name + '.', true);
        },
        function (error) {
          // a fresh list, with fresh stamps, for the recount
          if (error.code === 'stock_moved') loadBatches(function () { say(b.name + ': ' + error.error); });
        });
    };
    card.appendChild(row);
    return card;
  }

  $('search').onsubmit = function (e) { e.preventDefault(); if (!busy) loadBatches(); };
  $('uncounted').onchange = function () { loadBatches(); };
  $('back').onclick = openCounts;
  $('tab-count').onclick = openCounts;

  $('found').onsubmit = function (e) {
    e.preventDefault();
    if (busy) return;
    var note = $('found-note').value.trim(), qty = $('found-qty').value.trim();
    if (!note || !/^\d{1,7}$/.test(qty)) { say('Say what it is and how many.'); return; }
    api('PUT', 'stock-counts/' + current.id + '/lines', { lines: [{ note: note, counted_qty: Number(qty) }] }, function () {
      $('found-note').value = $('found-qty').value = '';
      say('Noted. It is not added to stock: enter it on the computer.', true);
    });
  };

  // ── owner dashboard (read only) ──
  function money(cents) {
    var minus = cents < 0 ? '-' : '', v = Math.abs(cents);
    var rupees = String(Math.floor(v / 100)).replace(/\B(?=(\d{3})+(?!\d))/g, ',');
    return minus + 'Rs ' + rupees + '.' + ('0' + (v % 100)).slice(-2);
  }

  function tile(parent, label, value) {
    var t = el('div', label, 'tile');
    t.appendChild(el('b', value));
    parent.appendChild(t);
  }

  function rows(parent, heading, list, left, right, empty) {
    parent.appendChild(el('h2', heading));
    var card = el('div', null, 'card');
    list.forEach(function (x) {
      var row = el('div', null, 'row');
      row.appendChild(el('span', left(x)));
      row.appendChild(el('span', right(x)));
      card.appendChild(row);
    });
    if (!list.length) card.appendChild(el('div', empty, 'muted'));
    parent.appendChild(card);
  }

  function openDashboard() {
    show('dash');
    api('GET', 'reports/dashboard', null, function (d) {
      var body = $('dash-body');
      clear(body);
      body.appendChild(el('h2', 'Today'));
      var tiles = el('div', null, 'tiles');
      tile(tiles, 'Sales', money(d.net_today_cents));
      tile(tiles, 'Bills', d.bills_today);
      tile(tiles, 'Yesterday', money(d.net_yesterday_cents));
      tile(tiles, 'Returns', money(d.returns_today_cents));
      tile(tiles, 'Low stock', d.low_count);
      tile(tiles, 'Out of stock', d.out_count);
      tile(tiles, 'Expiring', d.expiring_count);
      tile(tiles, 'Expired', d.expired_count);
      body.appendChild(tiles);
      var t = d.targets;
      if (t) {
        var against = function (net, target) { return target > 0 ? money(net) + ' of ' + money(target) : money(net) + ' (no target set)'; };
        rows(body, 'Targets', [
          ['Today', against(t.today_net_cents, t.today_target_cents)],
          ['Month ' + t.month, against(t.month_net_cents, t.month_target_cents)]
        ], function (x) { return x[0]; }, function (x) { return x[1]; }, '');
      }
      var names = { cash: 'Cash', card: 'Card', cheque: 'Cheque', qr: 'LankaQR', transfer: 'Transfer', credit: 'Pay later' };
      rows(body, 'Payments today', d.methods, function (m) { return names[m.name] || m.name; },
        function (m) { return money(m.value); }, 'No payments yet.');
      rows(body, 'Low stock', d.stock_alerts, function (s) { return s.name; },
        function (s) { return s.on_hand + ' of ' + s.min_stock; }, 'Nothing is low.');
      rows(body, 'Expiry', d.expiry, function (x) { return x.name + ' (' + x.batch_no + ')'; },
        function (x) { return x.expiry_date; }, 'Nothing is close to expiry.');
    });
  }

  $('tab-dash').onclick = openDashboard;
  $('refresh').onclick = openDashboard;

  // a reload keeps the sign-in of this tab
  token = sessionStorage.getItem('madara-token');
  user = JSON.parse(sessionStorage.getItem('madara-user') || 'null');
  if (token && user) signedIn();
  else signOut();
})();

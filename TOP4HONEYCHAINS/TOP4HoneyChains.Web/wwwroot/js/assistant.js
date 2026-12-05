// D-113: the assistant's panel (docs/design/assistant.md 6). Vanilla JS, no library. Everything shown is built with textContent:
// replies arrive as blocks of segments (text, bold, link, person), action cards as fields rendered by the server.
(function () {
    'use strict';
    var panel = document.getElementById('assistant-panel');
    var toggle = document.getElementById('assistant-toggle');
    if (!panel || !toggle) return;

    var S = JSON.parse(panel.getAttribute('data-strings') || '{}');
    var log = document.getElementById('assistant-log');
    var form = document.getElementById('assistant-form');
    var input = document.getElementById('assistant-input');
    var send = document.getElementById('assistant-send');
    var start = document.getElementById('assistant-start');
    var notice = document.getElementById('assistant-notice');
    var token = form.querySelector('input[name="__RequestVerificationToken"]').value;
    var user = document.documentElement.getAttribute('data-user') || 'anon';
    var convKey = 't4h.assistant.conversation.' + user;
    var noticeKey = 't4h.assistant.notice.' + user;
    var busy = false;

    function store(kind, key, value) {
        try { if (value == null) window[kind].removeItem(key); else window[kind].setItem(key, value); } catch (e) { /* private mode */ }
    }
    function read(kind, key) {
        try { return window[kind].getItem(key); } catch (e) { return null; }
    }

    function el(tag, cls, text) {
        var e = document.createElement(tag);
        if (cls) e.className = cls;
        if (text != null) e.textContent = text;
        return e;
    }

    // ---------------------------------------------------------------- open and close

    function open() {
        panel.hidden = false;
        document.documentElement.classList.add('asst-open');
        toggle.setAttribute('aria-expanded', 'true');
        if (!read('localStorage', noticeKey)) {
            notice.hidden = false;
            document.getElementById('assistant-notice-ok').focus();
        } else {
            input.focus();
        }
    }
    function close() {
        panel.hidden = true;
        document.documentElement.classList.remove('asst-open');
        toggle.setAttribute('aria-expanded', 'false');
        toggle.focus();
    }
    toggle.addEventListener('click', function () { panel.hidden ? open() : close(); });
    document.getElementById('assistant-close').addEventListener('click', close);
    panel.addEventListener('keydown', function (e) { if (e.key === 'Escape') { e.preventDefault(); close(); } });
    document.getElementById('assistant-notice-ok').addEventListener('click', function () {
        store('localStorage', noticeKey, '1');
        notice.hidden = true;
        input.focus();
    });
    document.getElementById('assistant-new').addEventListener('click', function () {
        store('sessionStorage', convKey, null);
        Array.prototype.slice.call(log.children).forEach(function (c) { if (c !== start) log.removeChild(c); });
        start.hidden = false;
        input.focus();
    });

    // ---------------------------------------------------------------- rendering

    function segments(parent, items) {
        (items || []).forEach(function (s) {
            if (s.t === 'link' && s.href && s.href.charAt(0) === '/' && s.href.charAt(1) !== '/') {
                var a = el('a', 'asst-link', s.v);
                a.href = s.href;
                parent.appendChild(a);
            } else if (s.t === 'person') {
                parent.appendChild(el('span', 'asst-person' + (s.v ? '' : ' is-hidden'), s.v || S['Assistant.Hidden']));
            } else if (s.t === 'bold') {
                parent.appendChild(el('strong', null, s.v));
            } else {
                parent.appendChild(document.createTextNode(s.v || ''));
            }
        });
    }

    function blocks(parent, list) {
        (list || []).forEach(function (b) {
            if (b.t === 'ul' || b.t === 'ol') {
                var l = el(b.t);
                (b.items || []).forEach(function (item) { var li = el('li'); segments(li, item); l.appendChild(li); });
                parent.appendChild(l);
            } else {
                var p = el('p');
                segments(p, (b.items || [])[0]);
                parent.appendChild(p);
            }
        });
    }

    function message(role, label) {
        var m = el('div', 'asst-msg asst-' + role);
        m.appendChild(el('span', 'visually-hidden', label + ': '));
        log.appendChild(m);
        return m;
    }

    function scroll() { log.scrollTop = log.scrollHeight; }

    function card(c) {
        var box = el('div', 'asst-card is-' + c.state);
        box.setAttribute('data-action', c.actionId);
        box.appendChild(el('p', 'asst-card-title', c.title));
        var dl = el('dl', 'asst-card-fields');
        (c.fields || []).forEach(function (f) { dl.appendChild(el('dt', null, f.label)); dl.appendChild(el('dd', null, f.value)); });
        box.appendChild(dl);
        var state = el('p', 'asst-card-state', S['Assistant.State.' + c.state] || c.state);
        state.setAttribute('role', 'status');
        box.appendChild(state);
        if (c.message) box.appendChild(el('p', 'asst-card-message', c.message));
        var row = el('div', 'asst-card-actions');
        if (c.state === 'open') {
            var ok = el('button', 'b-btn b-btn-honey asst-small', S['Assistant.Card.Confirm']);
            ok.type = 'button';
            ok.addEventListener('click', function () { decide(box, c.actionId, 'confirm'); });
            var no = el('button', 'b-btn b-btn-ghost asst-small', S['Assistant.Card.Cancel']);
            no.type = 'button';
            no.addEventListener('click', function () { decide(box, c.actionId, 'cancel'); });
            row.appendChild(ok);
            row.appendChild(no);
        }
        if (c.result) {
            var r = el('a', 'asst-link', c.result.label);
            r.href = c.result.href;
            row.appendChild(r);
        } else if (c.open) {
            var o = el('a', 'asst-link', c.open.label);
            o.href = c.open.href;
            row.appendChild(o);
        }
        box.appendChild(row);
        return box;
    }

    function decide(box, id, what) {
        box.querySelectorAll('button').forEach(function (b) { b.disabled = true; });
        post('/assistant/actions/' + encodeURIComponent(id) + '/' + what, null).then(function (c) {
            var next = card(c);
            box.parentNode.replaceChild(next, box);
            var focus = next.querySelector('a, button');
            if (focus) focus.focus();
        }).catch(function () {
            box.querySelectorAll('button').forEach(function (b) { b.disabled = false; });
            box.appendChild(el('p', 'asst-card-message', S['Assistant.Error']));
        });
    }

    function reply(r) {
        var m = message('bot', S['Assistant.Name']);
        if (r.notice) m.appendChild(el('p', 'asst-notice-line', r.notice));
        blocks(m, r.blocks);
        if (r.action) m.appendChild(card(r.action));
        if (r.fallback && r.fallback.href) {
            var a = el('a', 'asst-link', r.fallback.label);
            a.href = r.fallback.href;
            var p = el('p');
            p.appendChild(a);
            m.appendChild(p);
        }
        scroll();
    }

    // ---------------------------------------------------------------- the server

    function post(url, body) {
        return fetch(url, {
            method: 'POST', credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token, 'Accept': 'application/json' },
            body: body == null ? null : JSON.stringify(body)
        }).then(function (res) {
            if (res.headers.get('Content-Type') && res.headers.get('Content-Type').indexOf('json') >= 0) return res.json();
            throw new Error(String(res.status));
        });
    }

    function ask(text) {
        text = (text || '').trim();
        if (!text || busy) return;
        busy = true;
        start.hidden = true;
        message('user', S['Assistant.You']).appendChild(el('p', null, text));
        var wait = el('div', 'asst-msg asst-bot asst-wait', S['Assistant.Thinking']);
        log.appendChild(wait);
        log.setAttribute('aria-busy', 'true');
        send.disabled = true;
        input.value = '';
        scroll();
        post('/assistant/messages', { conversationId: read('sessionStorage', convKey), text: text }).then(function (r) {
            if (r.conversationId) store('sessionStorage', convKey, r.conversationId);
            else if (r.outcome === 'not_found') store('sessionStorage', convKey, null);
            log.removeChild(wait);
            reply(r);
        }).catch(function () {
            log.removeChild(wait);
            reply({ notice: S['Assistant.Error'] });
        }).then(function () {
            busy = false;
            send.disabled = false;
            log.removeAttribute('aria-busy');
            input.focus();
        });
    }

    form.addEventListener('submit', function (e) { e.preventDefault(); ask(input.value); });
    input.addEventListener('keydown', function (e) {
        if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); ask(input.value); }
    });
    panel.querySelectorAll('[data-suggest]').forEach(function (b) {
        b.addEventListener('click', function () { ask(b.textContent); });
    });
})();

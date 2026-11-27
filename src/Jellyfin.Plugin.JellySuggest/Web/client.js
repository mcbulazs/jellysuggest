/*
 * JellySuggest: a "More to explore" row of title suggestions under Jellyfin's search box.
 * Clicking a suggestion puts that title in the search box, so Jellyfin's results (and
 * Jellyfin Enhanced's Seerr row) search for the correctly spelled title.
 */
(function () {
    'use strict';
    if (window.__jellySuggest) {
        return;
    }
    window.__jellySuggest = true;

    var DEBOUNCE_MS = 150;
    var settings = null;
    var settingsPromise = null;

    function log() {
        var args = Array.prototype.slice.call(arguments);
        args.unshift('[jellysuggest]');
        console.debug.apply(console, args);
    }

    function api() {
        return window.ApiClient && window.ApiClient.accessToken && window.ApiClient.accessToken() ? window.ApiClient : null;
    }

    function loadSettings() {
        if (settings) {
            return Promise.resolve(settings);
        }
        if (!settingsPromise) {
            settingsPromise = api().getJSON(api().getUrl('JellySuggest/settings')).then(function (s) {
                settings = s;
                return s;
            }).catch(function (e) {
                settingsPromise = null;
                throw e;
            });
        }
        return settingsPromise;
    }

    function addStyles() {
        if (document.getElementById('jellysuggest-style')) {
            return;
        }
        var css = [
            '.jellysuggest{display:flex;align-items:center;gap:.6em;margin:.9em auto 0;max-width:min(54em,92vw);overflow-x:auto;scrollbar-width:none;padding:0 .2em .2em}',
            '.jellysuggest::-webkit-scrollbar{display:none}',
            '.jellysuggest[hidden]{display:none}',
            '.jellysuggest-label{flex:0 0 auto;opacity:.7;font-size:.9em;white-space:nowrap}',
            '.jellysuggest-chip{flex:0 0 auto;border:0;border-radius:.3em;padding:.55em 1em;font:inherit;font-size:.95em;font-weight:600;',
            'color:inherit;background:rgba(255,255,255,.12);cursor:pointer;white-space:nowrap;transition:background .15s}',
            '.jellysuggest-chip:hover,.jellysuggest-chip:focus-visible{background:rgba(255,255,255,.25);outline:none}',
            '.jellysuggest-chip.owned::after{content:"\\2022";margin-left:.45em;color:#00a4dc}'
        ].join('');
        var style = document.createElement('style');
        style.id = 'jellysuggest-style';
        style.textContent = css;
        document.head.appendChild(style);
    }

    // Jellyfin 12's search page is React: a plain `input.value = x` is undone on the next
    // render. Setting the value through the native setter and firing `input` makes React
    // (and anything else listening, like Jellyfin Enhanced) see it as typed.
    var nativeValueSetter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
    function setValue(input, value) {
        nativeValueSetter.call(input, value);
        input.dispatchEvent(new Event('input', { bubbles: true }));
        input.dispatchEvent(new Event('change', { bubbles: true }));
    }

    function attach(input) {
        input.setAttribute('data-jellysuggest', '1');
        addStyles();

        var anchor = input.closest('.searchFields') || input.parentElement;
        // If the page re-renders and leaves an old row behind, reuse it instead of adding another.
        var row = anchor.nextElementSibling && anchor.nextElementSibling.classList.contains('jellysuggest')
            ? anchor.nextElementSibling
            : document.createElement('div');
        row.className = 'jellysuggest';
        row.hidden = true;
        row.setAttribute('role', 'list');
        function anchorRow() {
            var a = input.closest('.searchFields') || input.parentElement;
            if (a && a.parentNode && a.nextSibling !== row) {
                a.parentNode.insertBefore(row, a.nextSibling);
            }
        }
        anchorRow();

        var timer = null;
        var seq = 0;
        var lastQuery = null;

        function render(items) {
            row.textContent = '';
            if (!items || !items.length) {
                row.hidden = true;
                return;
            }
            var label = document.createElement('span');
            label.className = 'jellysuggest-label';
            label.textContent = 'More to explore:';
            row.appendChild(label);
            items.forEach(function (s) {
                var chip = document.createElement('button');
                chip.type = 'button';
                chip.className = 'jellysuggest-chip' + (s.InLibrary || s.inLibrary ? ' owned' : '');
                chip.setAttribute('role', 'listitem');
                chip.textContent = s.Label || s.label;
                var year = s.Year || s.year;
                var kind = (s.Kind || s.kind) === 'tv' ? 'Series' : 'Movie';
                chip.title = kind + (year ? ' · ' + year : '') + ((s.InLibrary || s.inLibrary) ? ' · in your library' : '');
                chip.addEventListener('click', function () {
                    setValue(input, chip.textContent);
                    input.focus();
                });
                row.appendChild(chip);
            });
            row.hidden = false;
        }

        function update() {
            var client = api();
            if (!client) {
                render([]); // signed out
                return;
            }
            if (!settings) {
                loadSettings().then(update).catch(function (e) {
                    log('settings failed', e);
                });
                return;
            }
            if (!row.isConnected) {
                anchorRow();
            }
            var q = (input.value || '').trim();
            if (q === lastQuery) {
                return;
            }
            lastQuery = q;
            var mine = ++seq;
            if (!settings.enabled || q.length < (settings.minQueryLength || 2)) {
                render([]);
                return;
            }
            client.getJSON(client.getUrl('JellySuggest/suggest', { q: q })).then(function (items) {
                if (mine === seq) {
                    render(items);
                }
            }).catch(function (e) {
                if (mine === seq) {
                    lastQuery = null; // try again on the next keystroke
                }
                log('suggest failed', e);
            });
        }

        input.addEventListener('input', function () {
            clearTimeout(timer);
            timer = setTimeout(update, DEBOUNCE_MS);
        });
        update();
        log('attached');
    }

    function scan() {
        if (!api()) {
            return;
        }
        var inputs = document.querySelectorAll('#searchTextInput:not([data-jellysuggest]), input.searchfields-txtSearch:not([data-jellysuggest])');
        for (var i = 0; i < inputs.length; i++) {
            attach(inputs[i]);
        }
    }

    var pending = false;
    new MutationObserver(function () {
        if (!pending) {
            pending = true;
            requestAnimationFrame(function () {
                pending = false;
                scan();
            });
        }
    }).observe(document.documentElement, { childList: true, subtree: true });
    scan();
})();

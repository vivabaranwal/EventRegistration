// Small progressive enhancements. Every form works without JavaScript; this only adds
// confirmations, double-submit protection and a copy button. Bootstrap's bundle handles
// the mobile menu and dismissible alerts.
(function () {
    'use strict';

    // Ask before destructive actions: <form data-confirm="Delete this?">.
    document.addEventListener('submit', function (event) {
        var form = event.target;
        if (!(form instanceof HTMLFormElement)) return;

        var question = form.getAttribute('data-confirm');
        if (question && !window.confirm(question)) {
            event.preventDefault();
            return;
        }

        // Let jQuery Validation block the submit first; only lock the button on a real submit.
        if (window.jQuery && window.jQuery(form).data('validator') && !window.jQuery(form).valid()) return;

        if (form.hasAttribute('data-submit-once')) {
            var button = form.querySelector('button[type="submit"]');
            if (button && !button.disabled) {
                // Disable on the next tick so the button's own name/value is still submitted.
                window.setTimeout(function () {
                    button.disabled = true;
                    button.setAttribute('aria-busy', 'true');
                    var busy = button.getAttribute('data-busy-text');
                    if (busy) {
                        button.setAttribute('data-original-html', button.innerHTML);
                        button.textContent = busy;
                    }
                }, 0);
            }
        }
    });

    // Coming back with the browser's Back button can restore a page with a locked button.
    window.addEventListener('pageshow', function () {
        document.querySelectorAll('button[aria-busy="true"]').forEach(function (button) {
            button.disabled = false;
            button.removeAttribute('aria-busy');
            var original = button.getAttribute('data-original-html');
            if (original) button.innerHTML = original;
        });
    });

    // Copy buttons: <button data-copy-target="#id">.
    document.addEventListener('click', function (event) {
        var button = event.target.closest ? event.target.closest('[data-copy-target]') : null;
        if (!button) return;
        var input = document.querySelector(button.getAttribute('data-copy-target'));
        if (!input) return;

        var done = function () {
            var label = button.querySelector('[data-copy-label]');
            if (!label) return;
            var original = label.textContent;
            label.textContent = 'Copied';
            window.setTimeout(function () { label.textContent = original; }, 2000);
        };

        if (navigator.clipboard && window.isSecureContext) {
            navigator.clipboard.writeText(input.value).then(done, function () { input.select(); });
        } else {
            input.select();
            try { if (document.execCommand('copy')) done(); } catch (e) { /* the text stays selected */ }
        }
    });
})();

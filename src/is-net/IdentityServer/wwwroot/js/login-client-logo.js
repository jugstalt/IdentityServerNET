// Login: silently probe the client logo URL (data-client-logo); if it loads, use it as panel-logo background.
// Never shows a broken image — the panel-logo div always starts with the realm/global CSS logo.
(function () {
    var el = document.getElementById('login-panel-logo');
    var url = el && el.getAttribute('data-client-logo');
    if (!url) return;
    var probe = new Image();
    probe.onload = function () { el.style.backgroundImage = "url('" + url + "')"; };
    probe.src = url;
})();

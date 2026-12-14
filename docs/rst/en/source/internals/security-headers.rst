Security Headers and Content Security Policy
=============================================

Every page of *IdentityServerNET* (login, account management, admin area) is delivered with these
headers:

* ``Content-Security-Policy`` (see below)
* ``X-Content-Type-Options: nosniff``
* ``X-Frame-Options: SAMEORIGIN`` and ``frame-ancestors 'none'`` - pages cannot be embedded in frames
* ``Referrer-Policy``

Content Security Policy
-----------------------

.. code:: text

    default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; frame-ancestors 'none'; sandbox allow-forms allow-same-origin allow-scripts; base-uri 'self';

The most important rule is ``script-src 'self'``: the browser only executes JavaScript that is loaded
as a **file from the IdentityServerNET server itself**. Inline JavaScript is blocked. Even if an
attacker manages to inject HTML into a page, the browser will not run injected script code.

Styles are less restricted (``style-src 'self' 'unsafe-inline'``): ``<style>`` blocks and ``style``
attributes keep working.

.. warning::

    **Breaking change (v7):** Up to v7 the policy contained ``script-src 'self' 'unsafe-inline'``.
    Custom views, layouts or extensions (e.g. in a custom ``AssemblyName`` extension or in
    overridden Razor views) that use inline JavaScript **no longer work**. The browser blocks them
    and reports a CSP violation in the developer console.

    If such views cannot be changed right away, ``IdentityServer:Security:AllowInlineScripts: true``
    adds ``'unsafe-inline'`` to ``script-src`` again. This weakens the protection against injected
    script and is reported on the admin page *Security Check* - move the code into ``.js`` files and
    remove the setting as soon as possible.

What is blocked
---------------

* ``<script>`` blocks with code inside the page
* Event handler attributes such as ``onclick="..."``, ``onchange="..."``, ``onsubmit="..."``
* ``javascript:`` URLs, e.g. ``<a href="javascript:...">``
* Scripts from other hosts (CDNs), including ASP.NET ``asp-fallback-*`` tag helpers, which generate
  inline script

How to write JavaScript for custom views
----------------------------------------

* Put the code into a ``.js`` file under ``wwwroot`` and include it with
  ``<script src="~/js/my-script.js"></script>``. Serve third-party libraries locally, not from a CDN.
* Register event handlers in that file (``addEventListener`` or jQuery ``$(document).on(...)``)
  instead of ``on...`` attributes.
* Pass data from the server to the script via ``data-*`` attributes, e.g.
  ``<div id="chart" data-url="@Model.Url"></div>`` and ``element.dataset.url`` in the script.
  Razor encodes attribute values, so no extra escaping is needed.

The shared script ``~/js/is-net-ui.js`` (included by the standard layouts) already offers some helpers
that replace typical inline handlers:

* ``data-confirm="Really delete?"`` on a link or button shows a confirmation dialog first.
* ``data-post-link`` on a link sends it as a ``POST`` with the page's antiforgery token (the page
  must contain ``@Html.AntiForgeryToken()``). State-changing actions must never be plain ``GET`` links.
* ``aria-disabled="true"`` on a link disables it.

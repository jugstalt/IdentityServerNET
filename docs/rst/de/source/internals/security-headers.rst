Security-Header und Content Security Policy
===========================================

Jede Seite von *IdentityServerNET* (Login, Kontoverwaltung, Admin-Bereich) wird mit diesen Headern
ausgeliefert:

* ``Content-Security-Policy`` (siehe unten)
* ``X-Content-Type-Options: nosniff``
* ``X-Frame-Options: SAMEORIGIN`` und ``frame-ancestors 'none'`` - Seiten lassen sich nicht in
  Frames einbetten
* ``Referrer-Policy``

Content Security Policy
-----------------------

.. code:: text

    default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; frame-ancestors 'none'; sandbox allow-forms allow-same-origin allow-scripts; base-uri 'self';

Die wichtigste Regel ist ``script-src 'self'``: Der Browser führt nur JavaScript aus, das als
**Datei vom IdentityServerNET-Server selbst** geladen wird. Inline-JavaScript wird blockiert. Selbst
wenn es einem Angreifer gelingt, HTML in eine Seite einzuschleusen, führt der Browser eingeschleusten
Script-Code nicht aus.

Styles sind weniger streng geregelt (``style-src 'self' 'unsafe-inline'``): ``<style>``-Blöcke und
``style``-Attribute funktionieren weiterhin.

.. warning::

    **Breaking Change (v7):** Bis v7 enthielt die Policy ``script-src 'self' 'unsafe-inline'``.
    Eigene Views, Layouts oder Erweiterungen (z. B. in einem eigenen ``AssemblyName``-Erweiterungs-
    Assembly oder in überschriebenen Razor-Views), die Inline-JavaScript verwenden,
    **funktionieren nicht mehr**. Der Browser blockiert sie und meldet in der Entwicklerkonsole
    eine CSP-Verletzung.

    Lassen sich solche Views nicht sofort umstellen, fügt ``IdentityServer:Security:AllowInlineScripts: true``
    ``'unsafe-inline'`` wieder zu ``script-src`` hinzu. Das schwächt den Schutz gegen eingeschleustes
    Script und wird auf der Admin-Seite *Security Check* gemeldet - den Code möglichst bald in
    ``.js``-Dateien verschieben und die Einstellung wieder entfernen.

Was blockiert wird
------------------

* ``<script>``-Blöcke mit Code direkt in der Seite
* Event-Handler-Attribute wie ``onclick="..."``, ``onchange="..."``, ``onsubmit="..."``
* ``javascript:``-URLs, z. B. ``<a href="javascript:...">``
* Scripts von anderen Hosts (CDNs), auch die ASP.NET-Tag-Helper ``asp-fallback-*``, die
  Inline-Script erzeugen

So wird JavaScript für eigene Views geschrieben
-----------------------------------------------

* Den Code in eine ``.js``-Datei unter ``wwwroot`` legen und mit
  ``<script src="~/js/mein-script.js"></script>`` einbinden. Fremdbibliotheken lokal ausliefern,
  nicht von einem CDN.
* Event-Handler in dieser Datei registrieren (``addEventListener`` oder jQuery
  ``$(document).on(...)``) statt über ``on...``-Attribute.
* Daten vom Server über ``data-*``-Attribute an das Script übergeben, z. B.
  ``<div id="chart" data-url="@Model.Url"></div>`` und im Script ``element.dataset.url``.
  Razor encodiert Attributwerte, zusätzliches Escaping ist nicht nötig.

Das gemeinsame Script ``~/js/is-net-ui.js`` (in den Standard-Layouts eingebunden) bietet bereits
Helfer, die typische Inline-Handler ersetzen:

* ``data-confirm="Wirklich löschen?"`` an einem Link oder Button zeigt vorher einen
  Bestätigungsdialog.
* ``data-post-link`` an einem Link schickt ihn als ``POST`` mit dem Antiforgery-Token der Seite (die
  Seite muss ``@Html.AntiForgeryToken()`` enthalten). Zustandsändernde Aktionen dürfen nie einfache
  ``GET``-Links sein.
* ``aria-disabled="true"`` an einem Link deaktiviert ihn.

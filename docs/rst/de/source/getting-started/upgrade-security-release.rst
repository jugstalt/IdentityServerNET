Update auf das v7-Sicherheitsrelease
====================================

Dieses Release schließt mehrere Sicherheitslücken; alle Installationen sollten aktualisiert werden. Das
Kapitel beschreibt, was sich für eine bestehende Installation (Versionen bis einschließlich
``7.26.5001``) ändert und wie die Konfiguration danach nachgeschärft wird.

.. note::

    **Das Update funktioniert ohne Änderung der Konfiguration.** Solange ``IdentityServer:Security:Mode``
    nicht gesetzt ist, läuft der Server im Modus ``Compatible``: Fehlende Einstellungen fallen auf Werte
    zurück, mit denen bestehende Installationen weiter funktionieren - auch hinter einem Reverse-Proxy
    oder Ingress-Controller. Die Admin-Seite **Security Check** zeigt dann, welche Einstellungen
    nachgeschärft werden sollten.

Security-Modus
--------------

.. code:: javascript

    "IdentityServer": {
        "Security": {
            "Mode": "Strict"   // Compatible (Standard) | Strict
        }
    }

Der Modus bestimmt nur, was passiert, wenn eine Einstellung **fehlt**. Explizit konfigurierte
Einstellungen gelten immer, in beiden Modi.

.. list-table::
   :header-rows: 1
   :widths: 28 36 36

   * - Fehlende Einstellung
     - ``Compatible`` (Standard)
     - ``Strict``
   * - ``ForwardedHeaders:KnownProxies`` / ``KnownNetworks``
     - Forwarded-Header werden von Loopback **und allen privaten Netzen** übernommen (``10.0.0.0/8``,
       ``172.16.0.0/12``, ``192.168.0.0/16``, ``fc00::/7``)
     - Forwarded-Header werden nur von Loopback übernommen
   * - ``AllowedHosts``
     - Anfragen an andere Hostnamen als den Host aus ``PublicOrigin`` werden **gemeldet, nicht
       abgewiesen**
     - Anfragen an unbekannte Hostnamen erhalten ``400 Bad Request``
   * - ``IssuerUri``
     - Der Issuer wird wie in früheren Versionen aus der Anfrage gebildet
     - Der Issuer ist ``PublicOrigin``
   * - ``PublicOrigin``
     - Links in E-Mails werden aus der Anfrage gebildet
     - Der Server startet nicht

Unabhängig vom Modus betreffen einige Änderungen Clients, Admins und eigene Views - siehe
:ref:`upgrade-behaviour-de`.

Empfohlene Schritte nach dem Update
-----------------------------------

1. Als System-Administrator anmelden und **Admin → Security Check** öffnen. Die Startseite des
   Admin-Bereichs zeigt eine Zusammenfassung, solange offene Punkte bestehen. Dieselben Hinweise stehen
   beim Start im Log.
2. Die folgenden Punkte abarbeiten. Als *beobachtet* gekennzeichnete Punkte beruhen auf echten
   Anfragen: Den Server eine Weile laufen lassen (mit typischem Verkehr, Health-Probes und internen
   Aufrufern), bevor man sich darauf verlässt. Bei mehreren Instanzen oder Pods zeigt jede ihre eigenen
   Beobachtungen.
3. Sind alle Punkte erledigt, ``IdentityServer:Security:Mode`` auf ``Strict`` setzen.

.. _upgrade-hardening-de:

Vertrauenswürdige Proxies (``ForwardedHeaders``)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Header wie ``X-Forwarded-For`` bestimmen, welche Client-IP-Adresse der Server sieht (Rate-Limit,
Bot-Erkennung) und welches Schema und welchen Host er verwendet. Sie dürfen nur von den eigenen Proxies
übernommen werden. Im Modus ``Compatible`` ist jeder Host in einem privaten Netz vertrauenswürdig - das
Netz oder die Adressen des eigenen Proxys möglichst eng eintragen:

.. code:: yaml

    # Kubernetes: configmap.yaml - Pod-Netz des Ingress-Controllers
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS: "10.244.0.0/16"

.. code:: bash

    # Docker Compose: .env - Netz des Proxy-Containers
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS=172.18.0.0/16

Einzelne Proxy-Adressen gehören in ``IDENTITYSERVER__FORWARDEDHEADERS__KNOWNPROXIES``. Die IP-Adressen
der Ingress-Pods liefert ``kubectl get pods -n <ingress-namespace> -o wide``, das Docker-Netz
``docker network inspect <netzwerk>``.

Der Security Check meldet Anfragen mit Forwarded-Headern von Adressen, die **nicht** vertrauenswürdig
sind (für sie werden die Header ignoriert) - ist das der eigene Proxy, seine Adresse eintragen. Ohne
vertrauenswürdigen Proxy teilen sich alle Clients die IP-Adresse des Proxys (ein Rate-Limit für alle),
und der Server sieht ``http`` statt ``https``.

Alle Optionen beschreibt :doc:`configuration` (Abschnitt *Reverse Proxy, Forwarded-Header und
Host-Filter*).

Host-Filter (``AllowedHosts``)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Links in E-Mails, der Issuer und die Adressen im Discovery-Dokument müssen immer auf die öffentliche
Adresse zeigen. Der Host-Filter weist Anfragen an unbekannte Hostnamen ab. Im Modus ``Compatible``
meldet er sie nur: Der Security Check listet die gesehenen Hostnamen auf. Die legitimen davon eintragen
- typischerweise interne Service-Namen, über die andere Container den Server aufrufen:

.. code:: yaml

    IDENTITYSERVER__ALLOWEDHOSTS: "identityserver,identityserver.<namespace>.svc.cluster.local"

Sobald ``AllowedHosts`` gesetzt ist (oder der Modus ``Strict`` ist), erhalten Anfragen an andere Hosts
``400 Bad Request``. ``PublicOrigin`` und ``localhost`` sind immer erlaubt.

Health-Probes und Monitoring, die den Server über eine IP-Adresse aufrufen, müssen dann einen bekannten
Host senden:

.. code:: yaml

    livenessProbe:
      httpGet:
        path: /.well-known/openid-configuration
        port: 8080
        httpHeaders:
          - name: Host
            value: localhost

Issuer (``IssuerUri``)
~~~~~~~~~~~~~~~~~~~~~~

Clients prüfen, ob das ``iss`` jedes Tokens zum erwarteten Issuer passt. Im Modus ``Compatible`` wird
der Issuer weiterhin aus dem Host der Anfrage gebildet, den ein Aufrufer beeinflussen kann. Der Security
Check zeigt den aus echten Anfragen gebildeten Issuer und warnt, wenn er von dem Wert abweicht, den
``Strict`` verwenden würde (``PublicOrigin`` ohne abschließenden ``/``). Den Wert festschreiben, den die
Clients erwarten:

.. code:: yaml

    IDENTITYSERVER__ISSUERURI: "https://auth.example.com"

``PublicOrigin``
~~~~~~~~~~~~~~~~

``IDENTITYSERVER__PUBLICORIGIN`` ist die Grundlage für Links in E-Mails, den Host-Filter und den Issuer.
Der Wert muss exakt die URL enthalten, über die Benutzer und Clients den Server aufrufen (mit Pfad,
falls der Server unter einem Pfad läuft).

Produktionsmodus und Seeding
~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Ältere Vorlagen setzen ``ASPNETCORE_ENVIRONMENT=Development``. ``Development`` ist nur für die lokale
Entwicklung gedacht (detaillierte Fehlerseiten, Protokollierung personenbezogener Daten, kein HSTS). Auf
``Production`` umstellen. Das Seeding hat einen eigenen Schalter - eine bestehende Installation braucht
es meist nicht:

.. code:: yaml

    ASPNETCORE_ENVIRONMENT: "Production"
    # nur wenn weiter geseedet werden soll:
    IDENTITYSERVER__MIGRATIONS__ENABLED: "true"

Siehe :doc:`configuration` (Abschnitt *Migrations*).

Veraltete Einstellungen
~~~~~~~~~~~~~~~~~~~~~~~

Diese Schlüssel aus älteren Vorlagen haben keine Wirkung und können entfernt werden:

.. code:: yaml

    IDENTITYSERVER__CONFIGURE__USEHTTPSREDIRECTION: "false"         # richtig: IDENTITYSERVER__USEHTTPSREDIRECTION
    IDENTITYSERVER__CONFIGURE__ADDXFORWARDEDPROTOMIDDLEWARE: "true" # veraltet, KNOWNNETWORKS verwenden
    IDENTITYSERVER__ADDXFORWARDEDPROTOMIDDLEWARE: "true"            # veraltet, erzeugt eine Warnung

Signaturzertifikat
~~~~~~~~~~~~~~~~~~

Nach dem Update das **Signaturzertifikat erneuern**. Von älteren Versionen ausgestellte Tokens bleiben
bis zu ihrem Ablauf gültig; ein neues Zertifikat macht sie ungültig. Nebenwirkung: Alle bestehenden
Sitzungen und Tokens laufen einmal ab. Der Security Check weist darauf hin, solange das Zertifikat älter
als das Sicherheitsrelease ist.

.. _upgrade-behaviour-de:

Verhaltensänderungen in jedem Modus
-----------------------------------

**Clients und APIs**

* **Signing-API** (``/api/signing``): Clients brauchen den Scope ``signing-api``. Claims wie ``sub``,
  ``aud``, ``scope`` oder ``role`` werden abgelehnt, die Laufzeit ist auf 24 h begrenzt
  (``IdentityServer:Signing:MaxLifetimeSeconds``), und signierte Payload-Tokens haben den JWT-Typ
  ``custom+jwt`` statt ``at+jwt``. Interaktive Aufrufe brauchen die Rolle
  ``identityserver-signing-administrator``. Siehe :doc:`../accessories/signing`.
* **Secrets-Vault-API** und **Signing-API** nehmen nur noch echte Access-Tokens an (``typ=at+jwt`` mit
  ``client_id``-Claim).
* **Gesperrte Benutzer** und Benutzer mit Pflicht-Passwortwechsel bekommen keine Tokens mehr.

**Benutzer**

* Die **Registrierung** verrät nicht mehr, ob eine Adresse bereits existiert. Statt einer Fehlermeldung
  bekommt der Inhaber der Adresse eine E-Mail (neues Template ``account-exists.html``). Bei Registrierung
  über einen externen Login wird die Bestätigungsmail jetzt immer verschickt.
* Registrierung, Bestätigung beim externen Login und *Passwort vergessen* sind auf 10 Absendungen pro
  IP-Adresse in 10 Minuten begrenzt (``IdentityServer:RateLimiting:AccountMail``).

**Admins**

* **Data Transfer:** Jeder Bereich (Benutzer, Rollen, Clients, Ressourcen) braucht die passende
  Admin-Rolle. Exporte enthalten keine Zugangsdaten (Passwort-Hashes, 2FA-Daten), außer der System-Admin
  nimmt sie ausdrücklich mit.
* SVG-Logos und -Hintergründe werden mit einer Content Security Policy ausgeliefert, die Scripts
  blockiert.

**Eigene Views und Erweiterungen**

* Inline-JavaScript (``<script>``-Blöcke, ``onclick="..."``) blockiert der Browser. Lassen sich eigene
  Views nicht sofort umstellen, erlaubt ``IdentityServer:Security:AllowInlineScripts: true`` es wieder
  (der Security Check meldet das). Siehe :doc:`../internals/security-headers`.

Fehlersuche
-----------

Die meisten dieser Symptome treten nur im Modus ``Strict`` oder nach dem Setzen von ``KnownNetworks`` /
``AllowedHosts`` auf. Um eine Installation schnell wieder zum Laufen zu bringen,
``IdentityServer:Security:Mode`` auf ``Compatible`` setzen und die Seite Security Check prüfen.

.. list-table::
   :header-rows: 1
   :widths: 35 65

   * - Symptom
     - Ursache und Abhilfe
   * - ``429 Too Many Requests`` für viele Benutzer gleichzeitig
     - Der Proxy ist nicht vertrauenswürdig, alle Anfragen teilen seine IP. ``KNOWNNETWORKS``/``KNOWNPROXIES`` setzen.
   * - Discovery-Dokument enthält ``http://``-Adressen
     - Gleiche Ursache: ``X-Forwarded-Proto`` des Proxys wird ignoriert. ``KNOWNNETWORKS`` setzen.
   * - ``400 Bad Request`` (leere Seite)
     - Host-Filter: Der Host der Anfrage ist weder ``PublicOrigin`` noch in ``ALLOWEDHOSTS``. Host
       eintragen oder passenden ``Host``-Header senden (Probes).
   * - Pods starten ständig neu
     - Health-Probes ohne ``Host``-Header (siehe *Host-Filter*).
   * - Clients melden *invalid issuer*
     - Issuer weicht vom bisherigen ab. ``ISSUERURI`` auf den alten Wert setzen.
   * - Server startet nicht: *Strict requires IdentityServer:PublicOrigin*
     - ``PUBLICORIGIN`` setzen oder den Modus ``Compatible`` verwenden.
   * - Signing-API liefert ``403``
     - Dem Client fehlt der Scope ``signing-api``.
   * - Buttons oder Scripts in eigenen Views reagieren nicht, CSP-Fehler in der Browser-Konsole
     - Inline-JavaScript wird blockiert. In ``.js``-Dateien auslagern oder vorübergehend
       ``ALLOWINLINESCRIPTS`` setzen.

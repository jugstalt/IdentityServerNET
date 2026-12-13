Update auf das v7-Sicherheitsrelease
====================================

Dieses Release schließt mehrere Sicherheitslücken; alle Installationen sollten aktualisiert werden.
Einige der Korrekturen ändern bewusst
das Verhalten. Dieses Kapitel beschreibt, was bei einer bestehenden Installation (Versionen bis
einschließlich ``7.26.5001``) **vor** und **nach** dem Update zu prüfen ist.

.. warning::

    Läuft der Server hinter einem Reverse-Proxy, Ingress-Controller oder Load-Balancer (Kubernetes,
    Docker Compose mit nginx/Traefik, ...), **muss die Konfiguration angepasst werden** - sonst gilt das
    Rate-Limit für alle Benutzer gemeinsam und das Discovery-Dokument enthält ``http://``-Adressen.
    Siehe :ref:`upgrade-required-de`.

Wer muss was ändern?
--------------------

.. list-table::
   :header-rows: 1
   :widths: 30 70

   * - Betrieb
     - Notwendige Änderungen
   * - Kubernetes mit Ingress
     - ``KNOWNNETWORKS``, ``Host``-Header für Health-Probes, ``ALLOWEDHOSTS`` und Issuer prüfen
   * - Docker / Docker Compose hinter einem Proxy
     - ``KNOWNNETWORKS`` (Docker-Netz), ``ALLOWEDHOSTS`` und Issuer prüfen
   * - Windows (IIS) / Linux mit Proxy **auf demselben Host**
     - Meist nichts - Loopback ist standardmäßig vertrauenswürdig. ``PublicOrigin`` und Issuer prüfen.
   * - Direkt erreichbar ohne Proxy
     - ``PublicOrigin`` und Issuer prüfen.

Unabhängig vom Betrieb betreffen einige Änderungen Clients, Admins und eigene Views - siehe
:ref:`upgrade-behaviour-de`.

Warum die neue Konfiguration wichtig ist
----------------------------------------

Die neuen Einstellungen sind Teil der Sicherheitskorrekturen. Sie stellen sicher, dass Werte, die ein
Aufrufer von außen beeinflussen kann, keine sicherheitsrelevanten Entscheidungen mehr bestimmen.

Forwarded-Header nur von vertrauenswürdigen Proxies (``KnownProxies`` / ``KnownNetworks``)
    Header wie ``X-Forwarded-For`` bestimmen, welche Client-IP-Adresse der Server sieht (Rate-Limit,
    Bot-Erkennung) und welches Schema und welchen Host er verwendet. Solche Header dürfen nur von den
    eigenen Proxies übernommen werden. Das kann der Server nur, wenn er deren Adressen kennt - ohne diese
    Einstellung ignoriert er auch den eigenen Proxy und sieht dann nur noch eine Client-IP (die des
    Proxys) und ``http`` statt ``https``.

Host-Filter und ``PublicOrigin``
    Links in E-Mails, der Issuer und die Adressen im Discovery-Dokument müssen immer auf die echte
    öffentliche Adresse zeigen. ``PublicOrigin`` ist jetzt die einzige Quelle dafür, und der Host-Filter
    weist Anfragen an unbekannte Hostnamen ab. Deshalb müssen Health-Probes und interne Aufrufer einen
    bekannten Host senden (``localhost`` oder einen Eintrag in ``AllowedHosts``).

Fester Issuer (``IssuerUri``)
    Clients prüfen, ob das ``iss`` jedes Tokens zum erwarteten Issuer passt. Der Issuer ist jetzt ein
    fester Konfigurationswert; er muss nur exakt dem bisherigen Wert entsprechen, sonst lehnen Clients die
    Tokens nach dem Update ab.

Produktionsmodus und eigener Seeding-Schalter (``Migrations:Enabled``)
    Der Modus ``Development`` ist nur für die lokale Entwicklung gedacht: Er zeigt detaillierte
    Fehlerseiten, protokolliert mehr Daten und sendet keinen HSTS-Header. Das Seeding hat jetzt einen
    eigenen Schalter, erreichbare Server können also immer in ``Production`` laufen. Ohne explizites
    Passwort wird ein zufälliges Einmal-Admin-Passwort erzeugt.

Grenzen für die Signing-API (``Signing:MaxLifetimeSeconds``)
    Tokens aus der Payload-Signing-API sind für signierte Daten gedacht, nicht zur Authentifizierung.
    Inhalt und Laufzeit sind jetzt entsprechend eingeschränkt (Standard 24 h).

Rate-Limit für Konto-E-Mails (``RateLimiting:AccountMail``)
    Jede Registrierung und jedes *Passwort vergessen* verschickt eine E-Mail. Das Limit verhindert, dass
    der Server zum massenhaften Versand von E-Mails missbraucht wird.

Vor dem Update
--------------

Den aktuellen Issuer notieren. Er muss nach dem Update exakt gleich sein:

.. code:: bash

    curl -s https://<dein-host>/.well-known/openid-configuration | jq -r .issuer

.. code:: powershell

    (Invoke-RestMethod https://<dein-host>/.well-known/openid-configuration).issuer

.. _upgrade-required-de:

Notwendige Konfigurationsänderungen
-----------------------------------

1. Dem Reverse-Proxy vertrauen (``ForwardedHeaders``)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Bisher wurden die Header ``X-Forwarded-For``, ``X-Forwarded-Proto`` und ``X-Forwarded-Host`` **von jedem
Client** übernommen. Jetzt gelten diese Header nur noch von
vertrauenswürdigen Proxies - standardmäßig nur von Loopback (``127.0.0.1``, ``::1``).

Erreicht der Proxy den Server von einer anderen Adresse, ignoriert der Server die Header nach dem Update:

* alle Anfragen scheinen von der IP des Proxys zu kommen, **alle Clients teilen sich ein Rate-Limit**
  (30 Anfragen pro Minute an ``/connect/token``, 10 pro 10 Minuten für Registrierung und
  *Passwort vergessen*),
* der Server sieht ``http`` statt ``https``; die Endpoint-Adressen im Discovery-Dokument beginnen mit
  ``http://`` und Clients, die HTTPS-Metadaten verlangen, brechen ab.

Das Netz (oder die Adresse) des Proxys eintragen - so eng wie möglich, denn jeder Host darin kann
Client-IP-Adressen fälschen:

.. code:: yaml

    # Kubernetes: configmap.yaml - Pod-Netz des Ingress-Controllers
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS: "10.244.0.0/16"

.. code:: bash

    # Docker Compose: .env - Docker-Netze liegen meist in 172.16.0.0/12
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS=172.18.0.0/16

Einzelne Proxy-Adressen gehören in ``IDENTITYSERVER__FORWARDEDHEADERS__KNOWNPROXIES``. Die IP-Adressen
der Ingress-Pods liefert ``kubectl get pods -n <ingress-namespace> -o wide``, das Docker-Netz
``docker network inspect <netzwerk>``.

Alle Optionen beschreibt :doc:`configuration` (Abschnitt *Reverse Proxy, Forwarded-Header und
Host-Filter*).

2. Health-Probes brauchen einen ``Host``-Header (Kubernetes)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Neu: Ist ``PublicOrigin`` gesetzt, nimmt der Server nur noch Anfragen für den Host aus ``PublicOrigin``,
``localhost`` und die in ``AllowedHosts`` eingetragenen Hosts an; alle anderen erhalten
``400 Bad Request``. Kubelet schickt die Pod-IP als Host, die Probes schlagen fehl und Kubernetes startet
den Pod immer wieder neu. Den Header bei **beiden** Probes in ``deployment.yaml`` ergänzen:

.. code:: yaml

    livenessProbe:
      httpGet:
        path: /.well-known/openid-configuration
        port: 8080
        httpHeaders:
          - name: Host
            value: localhost

Dasselbe gilt für externes Monitoring, das den Server über eine IP-Adresse aufruft.

3. ``PublicOrigin`` muss gesetzt sein
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

``IDENTITYSERVER__PUBLICORIGIN`` ist jetzt die Grundlage für den Issuer, den Host-Filter und alle Links
in E-Mails. Der Wert muss exakt die URL enthalten, über die Benutzer und Clients den Server aufrufen (mit
Pfad, falls der Server unter einem Pfad läuft). Ohne ``PublicOrigin`` ist der Host-Filter aus und Links
werden aus der Anfrage gebildet.

Diese Einstellungen prüfen
--------------------------

4. Interne Aufrufe über den Service-Namen (``AllowedHosts``)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Rufen andere Pods oder Container den Server direkt auf - z. B. eine API mit
``Authority=http://identityserver:8080`` -, bekommen sie jetzt ``400 Bad Request``. Die internen Namen
erlauben:

.. code:: yaml

    IDENTITYSERVER__ALLOWEDHOSTS: "identityserver,identityserver.<namespace>.svc.cluster.local"

Anfragen über den Ingress sind nicht betroffen, solange der Ingress den Original-Host weiterreicht
(Standard bei nginx-ingress).

5. Issuer unverändert?
~~~~~~~~~~~~~~~~~~~~~~

Der Issuer (``iss``) ist jetzt immer ``PublicOrigin`` (ohne abschließenden ``/``) und wird nicht mehr
aus der Anfrage gebildet. Weicht der vor dem Update notierte Wert ab (``/`` am Ende, Groß-/
Kleinschreibung, Pfad), lehnen Clients die Tokens ab. Dann den alten Wert explizit setzen:

.. code:: yaml

    IDENTITYSERVER__ISSUERURI: "<bisheriger issuer>"

6. Veraltete Schlüssel entfernen
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Diese Schlüssel aus älteren Vorlagen hatten nie eine Wirkung (falscher Name) oder werden jetzt ignoriert:

.. code:: yaml

    IDENTITYSERVER__CONFIGURE__USEHTTPSREDIRECTION: "false"         # richtig: IDENTITYSERVER__USEHTTPSREDIRECTION
    IDENTITYSERVER__CONFIGURE__ADDXFORWARDEDPROTOMIDDLEWARE: "true" # veraltet, KNOWNNETWORKS verwenden
    IDENTITYSERVER__ADDXFORWARDEDPROTOMIDDLEWARE: "true"            # veraltet, erzeugt eine Warnung

Endet TLS am Proxy, ``IDENTITYSERVER__USEHTTPSREDIRECTION`` auf ``"false"`` setzen.

7. Produktionsmodus und Seeding
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Ältere Vorlagen setzen ``ASPNETCORE_ENVIRONMENT=Development``. Einen erreichbaren Server nie in diesem
Modus betreiben (Stacktraces, Protokollierung personenbezogener Daten, kein HSTS). Auf ``Production``
umstellen. Das Seeding hat jetzt einen eigenen Schalter - eine bestehende Installation braucht es meist
nicht:

.. code:: yaml

    ASPNETCORE_ENVIRONMENT: "Production"
    # nur wenn weiter geseedet werden soll:
    IDENTITYSERVER__MIGRATIONS__ENABLED: "true"

Siehe :doc:`configuration` (Abschnitt *Migrations*).

.. _upgrade-behaviour-de:

Verhaltensänderungen ohne Konfiguration
---------------------------------------

**Clients und APIs**

* **Signing-API** (``/api/signing``): Clients brauchen den Scope ``signing-api``. Claims wie ``sub``,
  ``aud``, ``scope`` oder ``role`` werden abgelehnt, die Laufzeit ist auf 24 h begrenzt
  (``IdentityServer:Signing:MaxLifetimeSeconds``), und signierte Payload-Tokens haben den JWT-Typ
  ``custom+jwt`` statt ``at+jwt``. Interaktive Aufrufe brauchen die Rolle
  ``identityserver-signing-administrator``. Siehe :doc:`../accessories/signing`.
* **Secrets-Vault-API** und **Signing-API** nehmen nur noch echte Access-Tokens an (``typ=at+jwt`` mit
  ``client_id``-Claim).
* **Gesperrte Benutzer** und Benutzer mit Pflicht-Passwortwechsel bekommen keine Tokens mehr - auch
  nicht über Refresh-Token oder den Password-Grant.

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
* **Logos und Hintergründe** werden nur noch als PNG, JPEG oder WebP ausgeliefert; alte SVG-Logos werden
  nicht mehr angezeigt.

**Eigene Views und Erweiterungen**

* Inline-JavaScript (``<script>``-Blöcke, ``onclick="..."``) blockiert der Browser. Siehe
  :doc:`../internals/security-headers`.

**Empfehlung:** Nach dem Update das **Signaturzertifikat erneuern**. Von älteren Versionen
ausgestellte Tokens bleiben bis zu ihrem Ablauf gültig; ein neues Zertifikat macht sie ungültig.
Nebenwirkung: Alle bestehenden
Sitzungen und Tokens laufen einmal ab.

Nach dem Update
---------------

1. Alle Pods/Container werden *ready* (Health-Probes laufen durch).
2. ``issuer`` im Discovery-Dokument ist unverändert, alle Endpoint-Adressen beginnen mit ``https://``.
3. Im Log stehen keine Warnungen zu ``TrustAllProxies`` oder ``AddXForwardedProtoMiddleware``.
4. Ein Login über einen Client funktioniert, ebenso interne API-Aufrufe.

Fehlersuche
-----------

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
     - Health-Probes ohne ``Host``-Header (siehe Schritt 2).
   * - Clients melden *invalid issuer*
     - Issuer weicht vom bisherigen ab. ``ISSUERURI`` auf den alten Wert setzen.
   * - Signing-API liefert ``403``
     - Dem Client fehlt der Scope ``signing-api``.
   * - Buttons oder Scripts in eigenen Views reagieren nicht, CSP-Fehler in der Browser-Konsole
     - Inline-JavaScript wird blockiert. In ``.js``-Dateien auslagern.

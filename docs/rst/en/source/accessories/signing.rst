Payload Signing
===============

With **Payload Signing**, any payload (dictionary) can be packaged into a JWT token.
The token can be created either through the *Admin page* or via an API call from an 
authorized client.

.. important::

    **Restrictions (since v7, security fix C1)**

    * Reserved protocol and authorization claims can't be signed: e.g. ``iss``, ``sub``, ``aud``,
      ``exp``, ``nbf``, ``iat``, ``jti``, ``scope``, ``scp``, ``client_id`` (and every ``client_*``),
      ``azp``, ``role``, ``roles``, ``groups``, ``amr``, ``acr``, ``idp``, ``auth_time``, ``sid``,
      ``cnf``, ``act``, ``realm``. Claim names may only contain letters, digits, ``_``, ``-`` and ``.``
      (no URI claim types). Such requests return ``success=false``.
    * The lifetime must be between 1 second and ``IdentityServer:Signing:MaxLifetimeSeconds``
      (default: ``86400`` = 24 h).
    * Interactive (cookie) calls of ``/api/signing`` require the global role
      ``identityserver-signing-administrator`` and are refused when ``DenySigningUI`` is set.
    * API clients (Bearer) need a genuine **access token** (JWT header ``typ=at+jwt``, claim
      ``client_id``) with audience ``signing-api`` **and** the scope ``signing-api``. Tokens without
      the scope get ``403``; other token types get ``401``.
    * Signed payload tokens carry the JWT header ``typ=custom+jwt`` (previously ``at+jwt``). They are
      no access tokens: the Secrets Vault API and the Signing API reject them (``401``).
      Validators that explicitly expected ``typ=at+jwt`` for payload tokens must accept
      ``custom+jwt`` instead (``SigningApiClient.GetValidated*`` does not check ``typ``).
    * The token issuer is always the IdentityServer issuer URI (it used to be derived from the request
      host or even the ``X-Forwarded-For`` header).

Creating a JWT Token via the Admin Page
---------------------------------------

To create a **JWT token** as an administrator, navigate to the ``Sign Payload UI`` section on the *Admin page*.

Here, a **payload** (dictionary) can be entered as JSON to generate a token:

.. image:: img/signing1.png
    :width: 300

The generated token will contain the following information:

.. image:: img/signing2.png
    :width: 300

Creating a JWT Token via the Signing API
----------------------------------------

The **Signing API** allows an authorized client to create JWT tokens with a custom payload. 
The following prerequisites must be met:

Setting up the API Resource
+++++++++++++++++++++++++++

First, the **API resource** must be set up (if not already configured).
To do this, go to the ``Resources (Identity & APIs)`` section on the *Admin page* and select ``API Resources``. 
Here, an **API resource** with the name ``signing-api`` must be created. If this resource does not yet exist, 
it can be added conveniently via the ``Add default API Resource`` option:

.. image:: img/signing3.png

.. note::

    Under ``Scopes``, the **API resource** should have a **scope** named ``signing-api``.
    This scope should be created automatically when adding the resource. If not, it must be added manually.

Creating an API Client
++++++++++++++++++++++

Next, a *client* with access to the **Signing API** must be created.
Go to the ``Clients`` section on the *Admin page* and create an **API client**:

.. image:: img/signing4.png

For this client, a **secret** must be assigned under ``Client Secrets``; the client will later use this secret 
to retrieve a token.
Under ``Scopes``, add the **API scope** ``signing-api`` to this client:

.. image:: img/signing5.png

Creating a Token via HTTP Request
+++++++++++++++++++++++++++++++++

First, a valid **Bearer token** must be retrieved:

.. code::

    POST https://localhost:44300/connect/token
    Content-Type: application/x-www-form-urlencoded

    grant_type=client_credentials
    &client_id=signing-client
    &client_secret=secret1
    &scope=signing-api
     
If an **access token** is returned, it can be used to create the 
**token** as follows:

.. code::

    POST https://localhost:44300/api/signing
    Authorization: Bearer eyJhbGciOiJSUzI1N...
    Content-Type: application/x-www-form-urlencoded

    name=doc1
    &hash=1234567890

Retrieving a Token via IdentityServerNET.Clients
++++++++++++++++++++++++++++++++++++++++++++++++

The **NuGet** package ``IdentityServerNET.Clients`` provides the following methods 
to access the **Signing API**:

.. code:: bash

    dotnet add package IdentityServerNET.Clients

.. code:: csharp

    using IdentityServerNET.Clients;

    // ...

    string issuerAddress = "https://localhost:44300",
           clientId = "signing-client", 
           clientSecret = "secret";

    var singingApiClient = new SigningApiClient(clientId, clientSecret);
    var signingResponse = await singingApiClient.SignData(issuerAddress, new NameValueCollection()
    {
        { "name", "doc1" },
        { "hash", "1234567890" }
    });

    if (signingResponse.Succeded == false)
    {
        throw new Exception($"Signing response error: {signingResponse.ErrorMessage}");
    }

    var token = signingResponse.SecurityToken

Token Validation
++++++++++++++++

A token from the **Signing API** can be passed to an application. This application can 
verify the token’s validity and query individual claims. .NET Core provides various 
methods for this purpose, and some methods are also included in the **NuGet** package 
``IdentityServerNET.Clients``.


.. code:: csharp

    string issuerAddress = "https://localhost:44300",
           token = "...", 

    // Validate a token and get a claim

    var hash = await SigningApiClient.GetValidatedClaimFromToken(
                token, 
                issuerAddress, 
                "hash"
            );
    // or
    var dictionay = await SigningApiClient.GetValidatedClaimsFromToken(
                token, 
                issuerAddress, 
                ["name", "hash"]
            );


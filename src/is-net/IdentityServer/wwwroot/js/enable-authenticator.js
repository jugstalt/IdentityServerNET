// Identity > Manage > EnableAuthenticator: render the authenticator QR code.
// The otpauth:// URI is read from the (attribute-encoded) data-url attribute, never written into script.
(function () {
    var target = document.getElementById("qrCode");
    var data = document.getElementById("qrCodeData");
    if (!target || !data || typeof QRCode === "undefined") return;

    new QRCode(target, {
        text: data.getAttribute("data-url"),
        width: 150,
        height: 150
    });
})();

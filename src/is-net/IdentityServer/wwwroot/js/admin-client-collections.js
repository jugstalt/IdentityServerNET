// Admin > Clients > Edit > Collections: once one collection textarea is being edited, lock all other
// collection forms on the page so only one collection is submitted at a time.
$(function () {
    $(".form-control")
        .on('keydown', function () {
            var self = this;
            $("form").each(function (i, form) {
                var $form = $(form);
                if ($form.find('.form-control')[0] !== self) {
                    $form.css('opacity', .5);
                    $form.find('.form-control').attr('readonly', 'readonly');
                    $form.find('.btn').attr('disabled', 'disabled');
                }
            });
        });
});

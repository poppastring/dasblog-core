(function () {
    'use strict';

    var menu = document.getElementById('dbc-admin-quick-access');
    var toggle = menu.querySelector('summary');
    var openedByHover = false;

    menu.addEventListener('pointerenter', function (event) {
        if (event.pointerType === 'mouse' && !menu.open) {
            openedByHover = true;
            menu.open = true;
        }
    });

    menu.addEventListener('pointerleave', function (event) {
        if (event.pointerType === 'mouse' && !menu.contains(document.activeElement)) {
            menu.open = false;
            openedByHover = false;
        }
    });

    toggle.addEventListener('click', function (event) {
        // A hover-opened menu should stay open on the first click.
        if (openedByHover && menu.open) {
            event.preventDefault();
        }
        openedByHover = false;
    });

    menu.addEventListener('keydown', function (event) {
        if (event.key === 'Escape' && menu.open) {
            event.preventDefault();
            menu.open = false;
            openedByHover = false;
            toggle.focus();
        }
    });

    menu.addEventListener('focusout', function (event) {
        if (!menu.contains(event.relatedTarget)) {
            menu.open = false;
            openedByHover = false;
        }
    });

    document.addEventListener('click', function (event) {
        if (!menu.contains(event.target)) {
            menu.open = false;
            openedByHover = false;
        }
    });
}());

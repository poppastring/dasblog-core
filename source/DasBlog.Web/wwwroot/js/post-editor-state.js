function initializePostEditorState() {
    const form = document.getElementById('EditPostForm');
    const editor = window.dasBlogEditor;
    if (!form || !editor) return;

    const key = 'dasblog-post-editor:' + window.location.pathname;
    const selectors = ['.jodit-workplace', '.jodit-wysiwyg', '.jodit-source', '.jodit-source__mirror'];

    form.addEventListener('submit', function (event) {
        if (!event.submitter || event.submitter.id !== 'hiddenSaveButton') return;

        const state = {
            mode: editor.getMode(),
            scroll: selectors.map(selector => editor.container.querySelector(selector)?.scrollTop || 0),
            pageX: window.scrollX,
            pageY: window.scrollY
        };
        try {
            sessionStorage.setItem(key, JSON.stringify(state));
        } catch (error) {
            console.warn('Could not preserve the post editor position:', error);
        }
    });

    let state;
    try {
        const saved = sessionStorage.getItem(key);
        sessionStorage.removeItem(key);
        if (!saved) return;
        state = JSON.parse(saved);
    } catch (error) {
        console.warn('Could not restore the post editor position:', error);
        return;
    }

    if (state.mode !== Jodit.MODE_SOURCE && state.mode !== Jodit.MODE_WYSIWYG) return;
    editor.setMode(state.mode);
    requestAnimationFrame(function () {
        requestAnimationFrame(function () {
            selectors.forEach(function (selector, index) {
                const element = editor.container.querySelector(selector);
                if (element && Number.isFinite(state.scroll?.[index])) element.scrollTop = state.scroll[index];
            });
            if (Number.isFinite(state.pageX) && Number.isFinite(state.pageY)) window.scrollTo(state.pageX, state.pageY);
        });
    });
}

if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initializePostEditorState);
} else {
    initializePostEditorState();
}

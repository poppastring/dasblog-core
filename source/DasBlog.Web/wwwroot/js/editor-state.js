function initializeEditorState() {
    const postForm = document.getElementById('EditPostForm');
    const themeTextarea = document.getElementById('theme-file-content');
    const staticTextarea = document.getElementById('static-page-content');
    const textarea = themeTextarea || staticTextarea;
    const form = postForm || textarea?.form;
    const editor = postForm ? window.dasBlogEditor : themeTextarea
        ? themeTextarea.nextElementSibling?.CodeMirror : staticTextarea?.jodit;
    if (!form || !editor) return;

    const themePath = themeTextarea ? form.elements.RelativePath?.value : null;
    if (themeTextarea && !themePath) return;
    const key = 'dasblog-editor:' + window.location.pathname + (themePath ? ':' + themePath : '');
    const selectors = ['.jodit-workplace', '.jodit-wysiwyg', '.jodit-source', '.jodit-source__mirror'];

    form.addEventListener('submit', function (event) {
        if (postForm && (!event.submitter || event.submitter.id !== 'hiddenSaveButton')) return;

        const state = {
            pageX: window.scrollX,
            pageY: window.scrollY
        };
        if (themeTextarea) {
            const scroll = editor.getScrollInfo();
            state.editorX = scroll.left;
            state.editorY = scroll.top;
        } else {
            state.mode = editor.getMode();
            state.scroll = selectors.map(selector => editor.container.querySelector(selector)?.scrollTop || 0);
        }
        try {
            sessionStorage.setItem(key, JSON.stringify(state));
        } catch (error) {
            console.warn('Could not preserve the editor position:', error);
        }
    });

    let state;
    try {
        const saved = sessionStorage.getItem(key);
        sessionStorage.removeItem(key);
        if (!saved) return;
        state = JSON.parse(saved);
    } catch (error) {
        console.warn('Could not restore the editor position:', error);
        return;
    }

    if (!themeTextarea) {
        if (state.mode !== Jodit.MODE_SOURCE && state.mode !== Jodit.MODE_WYSIWYG) return;
        editor.setMode(state.mode);
    }
    requestAnimationFrame(function () {
        requestAnimationFrame(function () {
            if (themeTextarea) {
                if (Number.isFinite(state.editorX) && Number.isFinite(state.editorY)) editor.scrollTo(state.editorX, state.editorY);
            } else {
                selectors.forEach(function (selector, index) {
                    const element = editor.container.querySelector(selector);
                    if (element && Number.isFinite(state.scroll?.[index])) element.scrollTop = state.scroll[index];
                });
            }
            if (Number.isFinite(state.pageX) && Number.isFinite(state.pageY)) window.scrollTo(state.pageX, state.pageY);
        });
    });
}

if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initializeEditorState);
} else {
    initializeEditorState();
}

// Document-level keyboard shortcuts for the writing view (catalog 15.17). Formatting shortcuts (Ctrl+B etc.)
// are handled inside the editor itself; these are the ones that act on documents and the workspace.
// Alt+←/→ move through browser history, like the Back/Forward buttons (the writing view follows the URL; see
// WriteProject.razor). Handling them here makes them work the same in every browser and in the desktop app.

const bindings = [
    { name: 'save', test: e => mod(e) && !e.shiftKey && !e.altKey && key(e, 's') },
    { name: 'find', test: e => mod(e) && !e.shiftKey && !e.altKey && key(e, 'f') },
    { name: 'replace', test: e => mod(e) && !e.shiftKey && !e.altKey && key(e, 'h') },
    { name: 'newScene', test: e => mod(e) && e.altKey && key(e, 'n') },
    { name: 'split', test: e => mod(e) && e.shiftKey && key(e, 'k') },
    { name: 'toggleSplit', test: e => mod(e) && (e.key === '\\' || e.code === 'Backslash') },
    { name: 'shortcuts', test: e => mod(e) && (e.key === '/' || e.code === 'Slash') },
    { name: 'back', test: e => e.altKey && !mod(e) && !e.shiftKey && e.key === 'ArrowLeft' },
    { name: 'forward', test: e => e.altKey && !mod(e) && !e.shiftKey && e.key === 'ArrowRight' },
];

const mod = e => e.ctrlKey || e.metaKey;
const key = (e, k) => e.key.toLowerCase() === k;

export function registerShortcuts(dotnetRef) {
    const handler = e => {
        const binding = bindings.find(b => b.test(e));
        if (!binding) return;
        e.preventDefault();
        e.stopPropagation();
        dotnetRef.invokeMethodAsync('OnShortcut', binding.name).catch(() => {});
    };
    document.addEventListener('keydown', handler, true);
    return { dispose: () => document.removeEventListener('keydown', handler, true) };
}

// Back/Forward through the documents opened in this window (the writing view follows the URL).
export function goBack() { history.back(); }

export function goForward() { history.forward(); }

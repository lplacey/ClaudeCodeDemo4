// Document-level keyboard shortcuts for the writing view (catalog 15.17). Formatting shortcuts (Ctrl+B etc.)
// are handled inside the editor itself; these are the ones that act on documents and the workspace.
// Alt+←/→ move through browser history, like the Back/Forward buttons (the writing view follows the URL; see
// WriteProject.razor). Handling them here makes them work the same in every browser and in the desktop app.
// Ctrl+Shift+F (distraction-free), F11 (full screen) and Ctrl+Shift+E (export) belong to the writing modes of Phase 1.2.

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
    { name: 'distractionFree', test: e => mod(e) && e.shiftKey && !e.altKey && key(e, 'f') },
    { name: 'export', test: e => mod(e) && e.shiftKey && !e.altKey && key(e, 'e') },
    { name: 'fullscreen', test: e => e.key === 'F11' && !mod(e) && !e.altKey && !e.shiftKey },
    // Phase 1.5: comment on the selection, and the document's history.
    { name: 'comment', test: e => mod(e) && e.altKey && !e.shiftKey && key(e, 'm') },
    { name: 'history', test: e => mod(e) && e.altKey && !e.shiftKey && key(e, 'h') },
    // Passive: Esc still closes menus, the find bar and dialogs; the writing view only uses it to leave distraction-free mode.
    { name: 'escape', test: e => e.key === 'Escape' && !mod(e) && !e.altKey, passive: true },
];

const mod = e => e.ctrlKey || e.metaKey;
const key = (e, k) => e.key.toLowerCase() === k;

export function registerShortcuts(dotnetRef) {
    const handler = e => {
        const binding = bindings.find(b => b.test(e));
        if (!binding) return;
        if (!binding.passive) {
            e.preventDefault();
            e.stopPropagation();
        }
        dotnetRef.invokeMethodAsync('OnShortcut', binding.name).catch(() => {});
    };
    const fullscreenChanged = () => dotnetRef.invokeMethodAsync('OnFullscreenChanged', !!document.fullscreenElement).catch(() => {});
    document.addEventListener('keydown', handler, true);
    document.addEventListener('fullscreenchange', fullscreenChanged);
    return {
        dispose: () => {
            document.removeEventListener('keydown', handler, true);
            document.removeEventListener('fullscreenchange', fullscreenChanged);
        },
    };
}

// Back/Forward through the documents opened in this window (the writing view follows the URL).
export function goBack() { history.back(); }

export function goForward() { history.forward(); }

// Full-screen writing (catalog 2.5). The desktop host turns the window itself full screen when the page asks.
export async function toggleFullscreen() {
    try {
        if (document.fullscreenElement) await document.exitFullscreen();
        else await document.documentElement.requestFullscreen({ navigationUI: 'hide' });
    } catch {
        // Not allowed here (for example an embedded frame); the button simply does nothing.
    }
    return !!document.fullscreenElement;
}

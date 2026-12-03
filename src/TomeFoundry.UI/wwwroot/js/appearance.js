// Applies the user's appearance and typography preferences to the document (every window, including detached panels).
// The interface theme "system" follows the operating system and updates live when it changes.

let current = null;
const media = window.matchMedia('(prefers-color-scheme: dark)');
media.addEventListener('change', () => current && apply(current));

export function applyPreferences(prefs) {
    current = prefs;
    apply(prefs);
}

function apply(p) {
    const root = document.documentElement;
    const theme = p.theme === 'system' ? (media.matches ? 'dark' : 'light') : p.theme;
    root.dataset.theme = theme;
    root.dataset.editorTheme = p.editorTheme;
    root.style.setProperty('--tf-editor-font', p.editorFont);
    root.style.setProperty('--tf-editor-size', `${p.editorFontSizePx}px`);
    root.style.setProperty('--tf-line-height', String(p.lineSpacing));
    root.style.setProperty('--tf-para-space', `${p.paragraphSpacingEm}em`);
    root.style.setProperty('--tf-indent', `${p.firstLineIndentEm}em`);
    root.style.setProperty('--tf-page-width', `${p.pageWidthPx}px`);
    root.style.setProperty('--tf-ui-font', p.interfaceFont);
    root.style.fontSize = `${(15 * p.interfaceScalePercent) / 100}px`;
}

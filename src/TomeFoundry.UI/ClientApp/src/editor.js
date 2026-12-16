// Tome Foundry rich-text editor: a thin wrapper over TipTap (ProseMirror) used from Blazor through JS interop.
// Bundled by build.mjs into wwwroot/lib/editor/tome-editor.js. Each editor instance is addressed by a numeric id.
//
// Content is exchanged as ProseMirror JSON (stored by the server) plus plain text (for word counts and search).
// Changes are reported to .NET with a short debounce (autosave), and immediately on flush/destroy.

import { Editor, Extension, Mark, mergeAttributes } from '@tiptap/core';
import StarterKit from '@tiptap/starter-kit';
import TextAlign from '@tiptap/extension-text-align';
import Highlight from '@tiptap/extension-highlight';
import { TextStyle, FontFamily, FontSize } from '@tiptap/extension-text-style';
import { Placeholder } from '@tiptap/extensions';
import { Plugin, PluginKey, TextSelection } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';

const AUTOSAVE_DELAY_MS = 1000;
const AUTOSAVE_MAX_WAIT_MS = 5000;
const SELECTION_THROTTLE_MS = 120;

const instances = new Map();
let nextId = 1;

// ---------------------------------------------------------------- style sheet support

// Named paragraph styles (catalog 2.35): paragraphs and headings carry the id of a project style.
const ParagraphStyle = Extension.create({
    name: 'paragraphStyle',
    addGlobalAttributes() {
        return [{
            types: ['paragraph', 'heading'],
            attributes: {
                styleId: {
                    default: null,
                    parseHTML: el => el.getAttribute('data-style'),
                    renderHTML: attrs => (attrs.styleId ? { 'data-style': attrs.styleId } : {}),
                },
            },
        }];
    },
    addCommands() {
        return {
            setParagraphStyle: styleId => ({ commands }) =>
                commands.updateAttributes('paragraph', { styleId }) | commands.updateAttributes('heading', { styleId }),
        };
    },
});

// Named character styles: a mark carrying the id of a project character style.
const CharacterStyle = Mark.create({
    name: 'charStyle',
    addAttributes() {
        return { styleId: { default: null, parseHTML: el => el.getAttribute('data-cstyle'), renderHTML: a => ({ 'data-cstyle': a.styleId }) } };
    },
    parseHTML() { return [{ tag: 'span[data-cstyle]' }]; },
    renderHTML({ HTMLAttributes }) { return ['span', mergeAttributes(HTMLAttributes), 0]; },
    addCommands() {
        return {
            setCharacterStyle: styleId => ({ commands }) =>
                styleId ? commands.setMark(this.name, { styleId }) : commands.unsetMark(this.name),
        };
    },
});

// ---------------------------------------------------------------- comments (catalog 2.18, 10.5, 15.25)

// A commented passage carries a comment mark with the comment's id. The marks themselves are invisible: only comments
// the server reports as open are highlighted (setComments), so resolved or deleted comments leave no trace in the text.
const commentKey = new PluginKey('tfComments');

const CommentMark = Mark.create({
    name: 'comment',
    inclusive: false,
    excludes: '', // passages can carry several comments
    addAttributes() {
        return { commentId: { default: null, parseHTML: el => el.getAttribute('data-comment'), renderHTML: a => (a.commentId ? { 'data-comment': a.commentId } : {}) } };
    },
    parseHTML() { return [{ tag: 'span[data-comment]' }]; },
    renderHTML({ HTMLAttributes }) { return ['span', mergeAttributes(HTMLAttributes), 0]; },
    addProseMirrorPlugins() {
        return [new Plugin({
            key: commentKey,
            state: {
                init: () => ({ open: new Set(), active: null }),
                apply(tr, value) {
                    const meta = tr.getMeta(commentKey);
                    return meta ? { ...value, ...meta } : value;
                },
            },
            props: {
                decorations(state) {
                    const { open, active } = commentKey.getState(state);
                    if (!open.size) return DecorationSet.empty;
                    const decorations = [];
                    state.doc.descendants((node, pos) => {
                        if (!node.isText) return;
                        for (const mark of node.marks) {
                            if (mark.type.name === 'comment' && open.has(mark.attrs.commentId)) {
                                decorations.push(Decoration.inline(pos, pos + node.nodeSize, {
                                    class: mark.attrs.commentId === active ? 'tf-comment is-active' : 'tf-comment',
                                }));
                            }
                        }
                    });
                    return DecorationSet.create(state.doc, decorations);
                },
            },
        })];
    },
});

/** The open comment at a document position, if any. */
function commentAt(state, pos) {
    const { open } = commentKey.getState(state);
    const $pos = state.doc.resolve(pos);
    const marks = [...($pos.nodeAfter?.marks || []), ...($pos.nodeBefore?.marks || [])];
    return marks.find(m => m.type.name === 'comment' && open.has(m.attrs.commentId))?.attrs.commentId || null;
}

/** Every range marked with the comment. */
function commentRanges(doc, commentId) {
    const ranges = [];
    doc.descendants((node, pos) => {
        if (node.isText && node.marks.some(m => m.type.name === 'comment' && m.attrs.commentId === commentId)) {
            const last = ranges[ranges.length - 1];
            if (last && last.to === pos) last.to = pos + node.nodeSize;
            else ranges.push({ from: pos, to: pos + node.nodeSize });
        }
    });
    return ranges;
}

// ---------------------------------------------------------------- find and replace

const searchKey = new PluginKey('tfSearch');

function findMatches(doc, query, caseSensitive) {
    const matches = [];
    if (!query) return matches;
    const needle = caseSensitive ? query : query.toLowerCase();
    doc.descendants((node, pos) => {
        if (!node.isTextblock) return true;
        // Map text offsets back to document positions, skipping non-text inline nodes.
        let text = '';
        const offsets = [];
        node.forEach((child, childOffset) => {
            if (child.isText) {
                for (let i = 0; i < child.text.length; i++) offsets.push(pos + 1 + childOffset + i);
                text += child.text;
            }
        });
        const hay = caseSensitive ? text : text.toLowerCase();
        let from = hay.indexOf(needle);
        while (from !== -1) {
            matches.push({ from: offsets[from], to: offsets[from + needle.length - 1] + 1 });
            from = hay.indexOf(needle, from + needle.length);
        }
        return false;
    });
    return matches;
}

const Search = Extension.create({
    name: 'tfSearch',
    addProseMirrorPlugins() {
        return [new Plugin({
            key: searchKey,
            state: {
                init: () => ({ query: '', caseSensitive: false, matches: [], index: -1 }),
                apply(tr, value, _old, newState) {
                    const meta = tr.getMeta(searchKey);
                    let next = meta ? { ...value, ...meta } : value;
                    if (meta || tr.docChanged) {
                        const matches = findMatches(newState.doc, next.query, next.caseSensitive);
                        let index = meta && 'index' in meta ? meta.index : next.index;
                        if (matches.length === 0) index = -1;
                        else if (index < 0 || index >= matches.length) index = 0;
                        next = { ...next, matches, index };
                    }
                    return next;
                },
            },
            props: {
                decorations(state) {
                    const s = searchKey.getState(state);
                    if (!s.matches.length) return DecorationSet.empty;
                    return DecorationSet.create(state.doc, s.matches.map((m, i) =>
                        Decoration.inline(m.from, m.to, { class: i === s.index ? 'tf-find-current' : 'tf-find-match' })));
                },
            },
        })];
    },
});

function searchState(editor) {
    const s = searchKey.getState(editor.state);
    return { count: s.matches.length, index: s.index };
}

function revealCurrentMatch(editor) {
    const s = searchKey.getState(editor.state);
    const m = s.matches[s.index];
    if (!m) return;
    editor.view.dispatch(editor.state.tr.setSelection(TextSelection.create(editor.state.doc, m.from, m.to)).scrollIntoView());
}

// ---------------------------------------------------------------- helpers

const plainText = editor => editor.getText({ blockSeparator: '\n' });
const countWords = text => (text.match(/\S+/g) || []).length;

function payload(editor) {
    const text = plainText(editor);
    return { json: JSON.stringify(editor.getJSON()), text, words: countWords(text), characters: text.replace(/\n/g, '').length };
}

function selectionState(editor) {
    const { from, to, empty } = editor.state.selection;
    const block = editor.state.selection.$from.parent;
    const textStyle = editor.getAttributes('textStyle');
    const selectedText = empty ? '' : editor.state.doc.textBetween(from, to, ' ');
    return {
        bold: editor.isActive('bold'),
        italic: editor.isActive('italic'),
        underline: editor.isActive('underline'),
        strike: editor.isActive('strike'),
        highlight: editor.isActive('highlight'),
        bulletList: editor.isActive('bulletList'),
        orderedList: editor.isActive('orderedList'),
        blockquote: editor.isActive('blockquote'),
        heading: block.type.name === 'heading' ? block.attrs.level : 0,
        align: block.attrs.textAlign || 'left',
        styleId: block.attrs.styleId || null,
        charStyleId: editor.getAttributes('charStyle').styleId || null,
        fontFamily: textStyle.fontFamily || null,
        fontSize: textStyle.fontSize || null,
        canUndo: editor.can().undo(),
        canRedo: editor.can().redo(),
        selectedWords: countWords(selectedText),
    };
}

function parseContent(json) {
    if (!json) return null;
    try { return JSON.parse(json); } catch { return null; }
}

// ---------------------------------------------------------------- typewriter scrolling (catalog 2.6)

// Keeps the line being written in the middle of the scrolling pane. The page has generous top and bottom padding in
// typewriter mode (app.css) so the first and last lines can reach the middle too.
function scrollParent(element) {
    for (let node = element.parentElement; node; node = node.parentElement) {
        const overflow = getComputedStyle(node).overflowY;
        if (overflow === 'auto' || overflow === 'scroll') return node;
    }
    return document.scrollingElement;
}

function centerCaret(inst) {
    inst.centerFrame = 0;
    if (!inst.typewriter || inst.editor.isDestroyed || !inst.editor.isFocused) return;
    const view = inst.editor.view;
    const coords = view.coordsAtPos(view.state.selection.head);
    const scroller = scrollParent(view.dom);
    const box = scroller.getBoundingClientRect();
    const offset = (coords.top + coords.bottom) / 2 - (box.top + box.height / 2);
    if (Math.abs(offset) > 2) scroller.scrollTop += offset;
}

function scheduleCenter(inst) {
    if (inst.typewriter && !inst.centerFrame) inst.centerFrame = requestAnimationFrame(() => centerCaret(inst));
}

// ---------------------------------------------------------------- last-chance save

// Normal saves go through Blazor within a second of typing. If the window closes inside that second, post the
// pending text directly. Browsers cap keepalive requests at 64 KB, so very large unsaved documents can't use this path.
const KEEPALIVE_LIMIT = 60000;
window.addEventListener('pagehide', () => {
    for (const inst of instances.values()) {
        if (!inst.dirty || !inst.saveUrl || inst.editor.isDestroyed) continue;
        const data = payload(inst.editor);
        const body = JSON.stringify({ contentJson: data.json, plainText: data.text });
        if (body.length > KEEPALIVE_LIMIT) continue;
        fetch(inst.saveUrl, { method: 'POST', keepalive: true, headers: { 'Content-Type': 'application/json', 'X-TF-Save': '1' }, body })
            .catch(() => {});
        inst.dirty = false;
    }
});

// ---------------------------------------------------------------- public API

export function createEditor(element, dotnetRef, options = {}) {
    const id = nextId++;
    const inst = {
        id, dotnetRef, saveUrl: options.saveUrl || null, dirty: false, timer: null, firstDirtyAt: 0, selTimer: null, saving: Promise.resolve(),
        typewriter: options.typewriter === true, centerFrame: 0,
    };

    inst.editor = new Editor({
        element,
        editable: options.editable !== false,
        content: parseContent(options.contentJson),
        extensions: [
            StarterKit.configure({ heading: { levels: [1, 2, 3] }, codeBlock: false, code: false, link: false }),
            TextAlign.configure({ types: ['heading', 'paragraph'], alignments: ['left', 'center', 'right', 'justify'] }),
            Highlight,
            TextStyle,
            FontFamily,
            FontSize,
            ParagraphStyle,
            CharacterStyle,
            CommentMark,
            Search,
            Placeholder.configure({ placeholder: options.placeholder || 'Start writing…' }),
        ],
        editorProps: {
            attributes: { class: 'tf-prose', spellcheck: 'true' },
            handleClick: (view, pos) => {
                const commentId = commentAt(view.state, pos);
                if (commentId) dotnetRef.invokeMethodAsync('OnCommentClicked', commentId).catch(() => {});
                return false;
            },
        },
        onUpdate: ({ transaction }) => {
            if (transaction.docChanged) scheduleSave(inst);
        },
        onSelectionUpdate: () => scheduleSelection(inst),
        onTransaction: ({ transaction }) => {
            scheduleSelection(inst);
            if (transaction.docChanged || transaction.selectionSet) scheduleCenter(inst);
        },
        onFocus: () => {
            dotnetRef.invokeMethodAsync('OnEditorFocused').catch(() => {});
            scheduleCenter(inst);
        },
    });

    instances.set(id, inst);
    scheduleSelection(inst);
    return id;
}

function scheduleSave(inst) {
    const now = Date.now();
    if (!inst.dirty) { inst.dirty = true; inst.firstDirtyAt = now; }
    clearTimeout(inst.timer);
    const wait = now - inst.firstDirtyAt >= AUTOSAVE_MAX_WAIT_MS ? 0 : AUTOSAVE_DELAY_MS;
    inst.timer = setTimeout(() => save(inst), wait);
    inst.dotnetRef.invokeMethodAsync('OnDirty').catch(() => {});
}

function save(inst) {
    clearTimeout(inst.timer);
    if (!inst.dirty || inst.editor.isDestroyed) return inst.saving;
    inst.dirty = false;
    const data = payload(inst.editor);
    inst.saving = inst.saving
        .then(() => inst.dotnetRef.invokeMethodAsync('OnContentChanged', data.json, data.text, data.words, data.characters))
        .catch(() => { inst.dirty = true; });
    return inst.saving;
}

function scheduleSelection(inst) {
    if (inst.selTimer) return;
    inst.selTimer = setTimeout(() => {
        inst.selTimer = null;
        if (!inst.editor.isDestroyed) {
            inst.dotnetRef.invokeMethodAsync('OnSelectionChanged', selectionState(inst.editor)).catch(() => {});
        }
    }, SELECTION_THROTTLE_MS);
}

/** Saves any pending change now. */
export function flush(id) {
    const inst = instances.get(id);
    return inst ? save(inst) : Promise.resolve();
}

/** Returns unsaved content (or null) and destroys the editor; the caller saves it. */
export function destroyEditor(id) {
    const inst = instances.get(id);
    if (!inst) return null;
    clearTimeout(inst.timer);
    clearTimeout(inst.selTimer);
    cancelAnimationFrame(inst.centerFrame);
    const pending = inst.dirty ? payload(inst.editor) : null;
    inst.editor.destroy();
    instances.delete(id);
    return pending;
}

/** Turns typewriter scrolling on or off for one editor. */
export function setTypewriter(id, on) {
    const inst = instances.get(id);
    if (!inst) return;
    inst.typewriter = !!on;
    scheduleCenter(inst);
}

export function setContent(id, json) {
    const inst = instances.get(id);
    if (!inst) return;
    inst.editor.commands.setContent(parseContent(json), { emitUpdate: false });
    inst.dirty = false;
}

export function stats(id) {
    const inst = instances.get(id);
    return inst ? payload(inst.editor) : null;
}

export function focus(id, where = 'end') {
    instances.get(id)?.editor.commands.focus(where);
}

/** Runs a formatting command. Returns false when the command doesn't apply. */
export function run(id, command, arg) {
    const inst = instances.get(id);
    if (!inst) return false;
    const chain = inst.editor.chain().focus();
    switch (command) {
        case 'bold': return chain.toggleBold().run();
        case 'italic': return chain.toggleItalic().run();
        case 'underline': return chain.toggleUnderline().run();
        case 'strike': return chain.toggleStrike().run();
        case 'highlight': return chain.toggleHighlight().run();
        case 'paragraph': return chain.setParagraph().run();
        case 'heading': return chain.toggleHeading({ level: arg }).run();
        case 'bulletList': return chain.toggleBulletList().run();
        case 'orderedList': return chain.toggleOrderedList().run();
        case 'blockquote': return chain.toggleBlockquote().run();
        case 'align': return chain.setTextAlign(arg).run();
        case 'fontFamily': return arg ? chain.setFontFamily(arg).run() : chain.unsetFontFamily().run();
        case 'fontSize': return arg ? chain.setFontSize(arg).run() : chain.unsetFontSize().run();
        case 'paragraphStyle': return chain.setParagraphStyle(arg || null).run();
        case 'characterStyle': return chain.setCharacterStyle(arg || null).run();
        case 'clearFormatting': return chain.unsetAllMarks().setParagraph().setParagraphStyle(null).run();
        case 'undo': return chain.undo().run();
        case 'redo': return chain.redo().run();
        case 'addComment': return !inst.editor.state.selection.empty && chain.setMark('comment', { commentId: arg }).run();
        case 'removeComment': return removeComment(inst, arg);
        default: return false;
    }
}

// ---- comments

/** The selected text (for quoting in a new comment), or '' when nothing is selected. */
export function selectedText(id) {
    const inst = instances.get(id);
    if (!inst) return '';
    const { from, to, empty } = inst.editor.state.selection;
    return empty ? '' : inst.editor.state.doc.textBetween(from, to, ' ').slice(0, 1000);
}

/** Highlights the open comments (ids) and, optionally, the active one. */
export function setComments(id, openIds, activeId) {
    const inst = instances.get(id);
    if (!inst || inst.editor.isDestroyed) return;
    inst.editor.view.dispatch(inst.editor.state.tr.setMeta(commentKey, { open: new Set(openIds || []), active: activeId || null }));
}

/** Selects and scrolls to a comment's passage. Returns false when the passage isn't in this document. */
export function focusComment(id, commentId) {
    const inst = instances.get(id);
    if (!inst) return false;
    const range = commentRanges(inst.editor.state.doc, commentId)[0];
    inst.editor.view.dispatch(inst.editor.state.tr.setMeta(commentKey, { active: commentId }));
    if (!range) return false;
    inst.editor.chain().focus().setTextSelection(range).scrollIntoView().run();
    return true;
}

function removeComment(inst, commentId) {
    const { state } = inst.editor;
    const type = state.schema.marks.comment;
    const ranges = commentRanges(state.doc, commentId);
    if (!ranges.length) return false;
    const tr = state.tr;
    for (const range of ranges) {
        tr.removeMark(range.from, range.to, type.create({ commentId }));
    }
    inst.editor.view.dispatch(tr);
    return true;
}

// ---- find / replace

export function find(id, query, caseSensitive) {
    const inst = instances.get(id);
    if (!inst) return { count: 0, index: -1 };
    const { from } = inst.editor.state.selection;
    const matches = findMatches(inst.editor.state.doc, query, caseSensitive);
    const index = matches.findIndex(m => m.from >= from);
    inst.editor.view.dispatch(inst.editor.state.tr.setMeta(searchKey, { query, caseSensitive, index: index === -1 ? 0 : index }));
    revealCurrentMatch(inst.editor);
    return searchState(inst.editor);
}

export function findStep(id, direction) {
    const inst = instances.get(id);
    if (!inst) return { count: 0, index: -1 };
    const s = searchKey.getState(inst.editor.state);
    if (!s.matches.length) return searchState(inst.editor);
    const index = (s.index + direction + s.matches.length) % s.matches.length;
    inst.editor.view.dispatch(inst.editor.state.tr.setMeta(searchKey, { index }));
    revealCurrentMatch(inst.editor);
    return searchState(inst.editor);
}

export function replaceCurrent(id, replacement) {
    const inst = instances.get(id);
    if (!inst) return { count: 0, index: -1 };
    const s = searchKey.getState(inst.editor.state);
    const m = s.matches[s.index];
    if (m) {
        inst.editor.view.dispatch(inst.editor.state.tr.insertText(replacement, m.from, m.to));
        revealCurrentMatch(inst.editor);
    }
    return searchState(inst.editor);
}

export function replaceAll(id, replacement) {
    const inst = instances.get(id);
    if (!inst) return 0;
    const s = searchKey.getState(inst.editor.state);
    if (!s.matches.length) return 0;
    const tr = inst.editor.state.tr;
    // Replace from the end so earlier positions stay valid.
    [...s.matches].reverse().forEach(m => tr.insertText(replacement, m.from, m.to));
    inst.editor.view.dispatch(tr);
    return s.matches.length;
}

export function clearFind(id) {
    const inst = instances.get(id);
    if (inst) inst.editor.view.dispatch(inst.editor.state.tr.setMeta(searchKey, { query: '', index: -1 }));
}

// ---- split at cursor (catalog 3.8 / 3.10)

/** Splits the document at the cursor into two documents. Returns null when the cursor is at the very start or end. */
export function splitAtCursor(id) {
    const inst = instances.get(id);
    if (!inst) return null;
    const { state } = inst.editor;
    const pos = state.selection.from;
    if (pos <= 1 || pos >= state.doc.content.size - 1) return null;
    const schema = state.schema;
    const toPayload = doc => {
        const text = doc.textBetween(0, doc.content.size, '\n', ' ');
        return { json: JSON.stringify(doc.toJSON()), text, words: countWords(text), characters: text.replace(/\n/g, '').length };
    };
    const before = schema.topNodeType.create(null, state.doc.cut(0, pos).content);
    const after = schema.topNodeType.create(null, state.doc.cut(pos).content);
    return { before: toPayload(before), after: toPayload(after) };
}

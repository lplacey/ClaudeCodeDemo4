// Workspace interop: drag panels between sidebars (SortableJS), detach panels into their own windows,
// and resize pinned sidebars. Blazor owns the layout state; this module only reports user gestures.
// Detached windows open with window.open, which the desktop host turns into native WebView2 windows.

const PANEL_WINDOW = { width: 420, height: 640 };

let dotnet = null;
let sortables = [];
const windows = new Map(); // panelId -> WindowProxy
let pollTimer = null;
let resizeCleanup = null;

export function initWorkspace(dotnetRef) {
    disposeWorkspace();
    dotnet = dotnetRef;

    for (const list of document.querySelectorAll('.tf-panel-list')) {
        sortables.push(Sortable.create(list, {
            group: 'tf-panels',
            draggable: '.tf-panel',
            handle: '.tf-panel-header',
            animation: 150,
            ghostClass: 'tf-panel-ghost',
            chosenClass: 'tf-panel-chosen',
            onStart: onDragStart,
            onEnd: onDragEnd,
        }));
    }

    document.addEventListener('click', onPopoutClick);
    document.addEventListener('keydown', onQuickSearchKey);
    resizeCleanup = initResizers();
    pollTimer = setInterval(pollClosedWindows, 1000);
}

export function disposeWorkspace() {
    sortables.forEach(s => s.destroy());
    sortables = [];
    document.removeEventListener('click', onPopoutClick);
    document.removeEventListener('keydown', onQuickSearchKey);
    if (resizeCleanup) { resizeCleanup(); resizeCleanup = null; }
    if (pollTimer) { clearInterval(pollTimer); pollTimer = null; }
    dotnet = null;
}

// Reopens panels that were detached when the layout was saved. window.open('', name) returns the existing
// window if it is still open (e.g. after reloading the main window), otherwise a new blank one we then navigate.
// Returns the ids that could not be opened (pop-up blocked) so Blazor can re-dock them.
export function restoreDetached(panels) {
    const blocked = [];
    for (const { id, bounds } of panels) {
        const win = window.open('', windowName(id), features(bounds));
        if (!win) {
            blocked.push(id);
            continue;
        }
        if (isBlank(win)) {
            win.location.href = panelUrl(id);
        }
        windows.set(id, win);
    }
    return blocked;
}

// Ctrl+K (⌘K) opens quick search from anywhere in the main window (catalog 15.10).
function onQuickSearchKey(e) {
    if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        dotnet?.invokeMethodAsync('OnQuickSearch').catch(() => {});
    }
}

// ---- manuscript tree drag and drop (Chapters panel) ----

let treeOrigin = null;

// Makes every child list in the tree sortable, with items movable between lists (reorder and re-parent).
// Called after each render; lists that are already bound are skipped. The server validates every move
// (for example a chapter can't go inside a chapter) and the panel re-renders from the result.
export function bindTree(root, dotnetRef) {
    root.__tfTreeRef = dotnetRef;
    for (const list of root.querySelectorAll('.tf-tree-children')) {
        if (list.__tfSortable) continue;
        list.__tfSortable = Sortable.create(list, {
            group: 'tf-tree',
            draggable: '.tf-tree-item',
            handle: '.tf-tree-row',
            filter: 'input',
            preventOnFilter: false,
            animation: 120,
            fallbackOnBody: true,
            swapThreshold: 0.65,
            emptyInsertThreshold: 8,
            onStart: evt => {
                document.body.classList.add('tf-dragging');
                treeOrigin = { parent: evt.item.parentNode, previous: evt.item.previousSibling };
            },
            onEnd: evt => {
                document.body.classList.remove('tf-dragging');
                if (evt.from === evt.to && evt.oldIndex === evt.newIndex) return;
                const nodeId = evt.item.dataset.nodeId;
                const parentId = evt.to.dataset.parentId;
                // Put the element back where Blazor rendered it; the panel re-renders from the saved tree.
                evt.item.remove();
                const { parent, previous } = treeOrigin;
                parent.insertBefore(evt.item, previous ? previous.nextSibling : parent.firstChild);
                treeOrigin = null;
                // Dropped on the Stash panel, which reports it itself (bindStashDrop).
                if (evt.to.dataset.stashDrop !== undefined) return;
                root.__tfTreeRef?.invokeMethodAsync('OnNodeMoved', nodeId, parentId, evt.newIndex);
            },
        });
    }
}

/**
 * Lets items from the Chapters tree be dropped on the Stash panel (catalog 3.11). The tree puts the dragged element
 * back where it was; this reports the item's id so the panel can stash it.
 */
export function bindStashDrop(zone, dotnetRef) {
    if (!(zone instanceof HTMLElement)) return; // not rendered (yet)
    zone.__tfStashRef = dotnetRef;
    if (zone.__tfSortable) return;
    zone.__tfSortable = Sortable.create(zone, {
        // Only the Chapters tree's lists, not every sortable list (corkboard cards, Scenes) that happens to pass over.
        group: { name: 'tf-stash', pull: false, put: ['tf-tree'] },
        draggable: '.tf-tree-item',
        sort: false,
        onAdd: evt => {
            const nodeId = evt.item.dataset.nodeId;
            if (nodeId && evt.from.classList.contains('tf-tree-children')) zone.__tfStashRef?.invokeMethodAsync('OnNodeDropped', nodeId);
        },
    });
}

/**
 * Makes a flat list sortable (Scenes panel, Characters and Locations, corkboard cards); reports moves as
 * (itemId, newIndex). Presses on form fields and buttons don't start a drag.
 */
export function bindList(list, dotnetRef) {
    if (!(list instanceof HTMLElement)) return; // not rendered (yet)
    list.__tfListRef = dotnetRef;
    if (list.__tfSortable) return;
    let start = null;
    list.__tfSortable = Sortable.create(list, {
        draggable: '[data-item-id]',
        filter: 'select, input, button, textarea',
        preventOnFilter: false,
        animation: 120,
        onStart: evt => { start = { previous: evt.item.previousSibling }; },
        onEnd: evt => {
            if (evt.oldIndex === evt.newIndex) return;
            evt.item.remove();
            list.insertBefore(evt.item, start.previous ? start.previous.nextSibling : list.firstChild);
            list.__tfListRef?.invokeMethodAsync('OnItemMoved', evt.item.dataset.itemId, evt.newIndex);
        },
    });
}

// ---- detached panel window side ----

export function initPanelWindow(panelId) {
    // Tell the server the panel is coming back to its sidebar, including where this window was.
    window.addEventListener('pagehide', () => {
        const bounds = { x: window.screenX, y: window.screenY, width: window.outerWidth, height: window.outerHeight };
        navigator.sendBeacon(`/workspace/panels/${encodeURIComponent(panelId)}/redock`,
            new Blob([JSON.stringify(bounds)], { type: 'application/json' }));
    });
}

export function closePanelWindow() {
    window.close();
}

// ---- internals ----

// Blazor renders a marker comment in front of each panel component. Sortable moves only the panel element,
// so remember the exact node it followed to put it back precisely (see revertDomMove).
function onDragStart(evt) {
    // tf-dragging-panel makes panel contents ignore the pointer during the drag, so nested drag lists (the
    // Chapters tree, the Scenes list) don't swallow the events the sidebar needs to reorder panels.
    document.body.classList.add('tf-dragging', 'tf-dragging-panel');
    origin = { parent: evt.item.parentNode, previous: evt.item.previousSibling };
}

let origin = null;

function onDragEnd(evt) {
    document.body.classList.remove('tf-dragging', 'tf-dragging-panel');
    const panelId = evt.item.dataset.panelId;
    const moved = evt.from !== evt.to || evt.oldIndex !== evt.newIndex;

    // Put the element back where Blazor rendered it; Blazor re-renders from the updated layout.
    if (moved) {
        revertDomMove(evt);
    }

    const e = evt.originalEvent;
    if (isOutsideWindow(e)) {
        popOut(panelId, e.screenX, e.screenY);
    } else if (moved && dotnet) {
        dotnet.invokeMethodAsync('OnPanelMoved', panelId, evt.to.dataset.dock, evt.newIndex);
    }
}

// Restores the panel element to exactly where Blazor rendered it: directly after its own marker comment.
// Inserting relative to the neighbouring panel element instead would place it after the neighbour's marker,
// desynchronising Blazor's view of the DOM so the following re-render has no visible effect.
function revertDomMove(evt) {
    const item = evt.item;
    const parent = origin?.parent ?? evt.from;
    const previous = origin?.previous ?? null;
    item.remove();
    parent.insertBefore(item, previous ? previous.nextSibling : parent.firstChild);
    origin = null;
}

// A native drag that ends beyond the window edges means "drop it on the desktop".
function isOutsideWindow(e) {
    if (!e || e.type !== 'dragend') {
        return false;
    }
    const noPosition = e.clientX === 0 && e.clientY === 0 && e.screenX === 0 && e.screenY === 0;
    if (noPosition) {
        return false;
    }
    return e.clientX < 0 || e.clientY < 0 || e.clientX > window.innerWidth || e.clientY > window.innerHeight;
}

function onPopoutClick(e) {
    const button = e.target.closest('[data-tf-popout]');
    if (button) {
        e.preventDefault();
        e.stopPropagation();
        popOut(button.dataset.tfPopout, e.screenX, e.screenY);
    }
}

// Opens the window synchronously inside the user gesture (so pop-up blockers allow it), then tells Blazor.
function popOut(panelId, screenX, screenY) {
    const bounds = {
        x: Math.max(0, Math.round((screenX ?? window.screenX + 80) - 40)),
        y: Math.max(0, Math.round((screenY ?? window.screenY + 80) - 20)),
        width: PANEL_WINDOW.width,
        height: PANEL_WINDOW.height,
    };
    const win = window.open(panelUrl(panelId), windowName(panelId), features(bounds));
    if (!win) {
        dotnet?.invokeMethodAsync('OnPopupBlocked', panelId);
        return;
    }
    windows.set(panelId, win);
    dotnet?.invokeMethodAsync('OnPanelDetached', panelId, bounds.x, bounds.y, bounds.width, bounds.height);
}

function pollClosedWindows() {
    for (const [panelId, win] of windows) {
        if (win.closed) {
            windows.delete(panelId);
            dotnet?.invokeMethodAsync('OnDetachedWindowClosed', panelId);
        }
    }
}

function initResizers() {
    const onPointerDown = e => {
        const handle = e.target.closest('.tf-resizer');
        if (!handle) {
            return;
        }
        e.preventDefault();
        const dock = handle.dataset.dock;
        const sidebar = handle.closest('.tf-sidebar');
        const shell = sidebar.closest('.tf-shell');
        const cssVar = dock === 'Left' ? '--tf-left-width' : '--tf-right-width';
        const startX = e.clientX;
        const startWidth = sidebar.getBoundingClientRect().width;
        let width = startWidth;
        handle.setPointerCapture(e.pointerId);
        document.body.classList.add('tf-resizing');

        const onMove = ev => {
            const delta = dock === 'Left' ? ev.clientX - startX : startX - ev.clientX;
            width = Math.min(560, Math.max(200, Math.round(startWidth + delta)));
            shell.style.setProperty(cssVar, `${width}px`);
        };
        const onUp = () => {
            handle.removeEventListener('pointermove', onMove);
            handle.removeEventListener('pointerup', onUp);
            document.body.classList.remove('tf-resizing');
            dotnet?.invokeMethodAsync('OnSidebarResized', dock, width);
        };
        handle.addEventListener('pointermove', onMove);
        handle.addEventListener('pointerup', onUp);
    };
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
}

function panelUrl(panelId) {
    return `/panel/${encodeURIComponent(panelId)}`;
}

function windowName(panelId) {
    return `tf-panel-${panelId}`;
}

function features(bounds) {
    const b = bounds ?? { x: window.screenX + 80, y: window.screenY + 80, ...PANEL_WINDOW };
    return `popup,width=${b.width},height=${b.height},left=${b.x},top=${b.y}`;
}

function isBlank(win) {
    try {
        return win.location.href === 'about:blank';
    } catch {
        return false;
    }
}

// Kept in step with the 768px media queries in admin.css and the mobile-breakpoint
// attributes on every <ck-responsive-table>. See the note in admin.css for the full set.
const MOBILE_BREAKPOINT = 768;

document.addEventListener('DOMContentLoaded', initializeAdminPage);

function initializeAdminPage() {
    const sidebar = initializeSidebar();

    initializeUserMenu();
    initializeTooltips(sidebar.burger);
    initializeScopeDeletionDialog();
    initializeDialogCloseButtons();
    initializeDialogFocusReturn();
    initializeCopyButtons();
}

function initializeSidebar() {
    const storageKey = 'admin_sidebar_collapsed';
    document.documentElement.classList.remove('sidebar-collapsed-preload');

    const burger = document.getElementById('burger');
    const sidebar = document.getElementById('sidebar');
    const sidebarClose = document.getElementById('sidebarClose');
    const sidebarBackdrop = document.getElementById('sidebarBackdrop');
    const skipLink = document.querySelector('.skip-link');
    const header = document.querySelector('header.header');
    const main = document.querySelector('main.main');

    function isMobileViewport() {
        return window.innerWidth <= MOBILE_BREAKPOINT;
    }

    function setInert(element, value) {
        if (!element) {
            return;
        }

        element.inert = value;
        if (value) {
            element.setAttribute('inert', '');
        } else {
            element.removeAttribute('inert');
        }
    }

    function setSidebarDialogAttributes(isDialog) {
        if (!sidebar) {
            return;
        }

        if (isDialog) {
            sidebar.setAttribute('role', 'dialog');
            sidebar.setAttribute('aria-modal', 'true');
            sidebar.setAttribute('aria-label', 'Admin navigation');
        } else {
            sidebar.removeAttribute('role');
            sidebar.removeAttribute('aria-modal');
            sidebar.removeAttribute('aria-label');
        }
    }

    // One path for every desktop collapse, mobile open/close, and resize
    // transition so CSS classes, aria-expanded, dialog ARIA, and inert stay in lockstep.
    function syncSidebarState() {
        if (isMobileViewport()) {
            if (!sidebar) {
                document.body.classList.remove('sidebar-open');
                burger?.setAttribute('aria-expanded', 'false');
                setInert(header, false);
                setInert(main, false);
                setInert(skipLink, false);
                return;
            }

            const open = document.body.classList.contains('sidebar-open');
            burger?.setAttribute('aria-expanded', String(open));
            setSidebarDialogAttributes(open);
            setInert(sidebar, !open);
            setInert(header, open);
            setInert(main, open);
            setInert(skipLink, open);
            return;
        }

        document.body.classList.remove('sidebar-open');
        const expanded = !document.body.classList.contains('collapsed');
        burger?.setAttribute('aria-expanded', String(expanded));
        setSidebarDialogAttributes(false);
        setInert(sidebar, false);
        setInert(header, false);
        setInert(main, false);
        setInert(skipLink, false);
    }

    function setDesktopCollapsed(collapsed) {
        document.body.classList.toggle('collapsed', collapsed);
        document.documentElement.classList.remove('sidebar-collapsed-preload');

        try {
            localStorage.setItem(storageKey, String(collapsed));
        } catch {
        }

        syncSidebarState();
    }

    function setMobileOpen(open, {returnFocus = false} = {}) {
        if (!sidebar) {
            document.body.classList.remove('sidebar-open');
            syncSidebarState();
            return;
        }

        document.body.classList.toggle('sidebar-open', open);
        syncSidebarState();

        if (open) {
            const focusTarget = sidebarClose
                || sidebar?.querySelector('a, button, [tabindex]:not([tabindex="-1"])')
                || sidebar;
            focusTarget?.focus();
        } else if (returnFocus) {
            burger?.focus();
        }
    }

    try {
        if (localStorage.getItem(storageKey) === 'true') {
            document.body.classList.add('collapsed');
        }
    } catch {
    }

    syncSidebarState();

    if (burger) {
        burger.addEventListener('click', () => {
            if (isMobileViewport()) {
                setMobileOpen(!document.body.classList.contains('sidebar-open'), {returnFocus: true});
            } else {
                setDesktopCollapsed(!document.body.classList.contains('collapsed'));
            }
        });
    }

    if (sidebarClose) {
        sidebarClose.addEventListener('click', () => {
            if (document.body.classList.contains('sidebar-open')) {
                setMobileOpen(false, {returnFocus: true});
            }
        });
    }

    if (sidebarBackdrop) {
        sidebarBackdrop.addEventListener('click', () => {
            if (document.body.classList.contains('sidebar-open')) {
                setMobileOpen(false, {returnFocus: true});
            }
        });
    }

    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !isMobileViewport() || !document.body.classList.contains('sidebar-open')) {
            return;
        }

        setMobileOpen(false, {returnFocus: true});
    });

    window.addEventListener('resize', syncSidebarState);

    return {burger};
}

function initializeUserMenu() {
    const userMenu = document.getElementById('userMenu');
    const userButton = document.getElementById('userBtn');

    if (!userMenu || !userButton) {
        return;
    }

    // One path for every open and close, so the class the CSS reads and the
    // aria-expanded the button reports can never drift apart.
    function setOpen(open) {
        userMenu.classList.toggle('open', open);
        userButton.setAttribute('aria-expanded', String(open));
    }

    userButton.addEventListener('click', () => {
        setOpen(!userMenu.classList.contains('open'));
    });

    document.addEventListener('click', event => {
        if (!userMenu.contains(event.target)) {
            setOpen(false);
        }
    });

    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !userMenu.classList.contains('open')) {
            return;
        }

        // Closing hides the menu, so focus inside it has to be moved somewhere
        // deliberate rather than being dropped back to the document.
        const closingFocusedMenu = userMenu.contains(document.activeElement);
        setOpen(false);

        if (closingFocusedMenu) {
            userButton.focus();
        }
    });
}

function initializeTooltips(burger) {
    const tooltipId = 'sidebar-tooltip';
    const hideDelayMs = 120;
    const tooltip = document.createElement('div');
    tooltip.id = tooltipId;
    tooltip.className = 'tip';
    tooltip.setAttribute('role', 'tooltip');
    document.body.appendChild(tooltip);

    let tooltipTarget = null;
    let hideTimer = null;

    function cancelHide() {
        if (hideTimer !== null) {
            window.clearTimeout(hideTimer);
            hideTimer = null;
        }
    }

    function setDescribedBy(element) {
        const current = element.getAttribute('aria-describedby');
        const ids = current ? current.split(/\s+/).filter(Boolean) : [];
        if (!ids.includes(tooltipId)) {
            ids.push(tooltipId);
            element.setAttribute('aria-describedby', ids.join(' '));
        }
    }

    function clearDescribedBy(element) {
        const current = element.getAttribute('aria-describedby');
        if (!current) {
            return;
        }

        const remaining = current.split(/\s+/).filter(id => id && id !== tooltipId);
        if (remaining.length > 0) {
            element.setAttribute('aria-describedby', remaining.join(' '));
        } else {
            element.removeAttribute('aria-describedby');
        }
    }

    function hideTooltip() {
        cancelHide();
        tooltip.classList.remove('show');
        if (tooltipTarget) {
            clearDescribedBy(tooltipTarget);
            tooltipTarget = null;
        }
    }

    function scheduleHide() {
        cancelHide();
        hideTimer = window.setTimeout(hideTooltip, hideDelayMs);
    }

    function showTooltip(target) {
        if (!document.body.classList.contains('collapsed') || window.innerWidth <= MOBILE_BREAKPOINT || !target.dataset.tip) {
            return;
        }

        cancelHide();
        if (tooltipTarget && tooltipTarget !== target) {
            clearDescribedBy(tooltipTarget);
        }

        tooltipTarget = target;
        tooltip.textContent = target.dataset.tip;
        setDescribedBy(target);

        const targetBounds = target.getBoundingClientRect();
        tooltip.style.top = `${targetBounds.top + targetBounds.height / 2 - tooltip.offsetHeight / 2}px`;
        tooltip.style.left = `${targetBounds.right + 8}px`;
        tooltip.classList.add('show');
    }

    document.querySelectorAll('[data-tip]').forEach(element => {
        element.addEventListener('mouseenter', () => showTooltip(element));
        element.addEventListener('mouseleave', scheduleHide);
        element.addEventListener('focus', () => showTooltip(element));
        element.addEventListener('blur', hideTooltip);
    });

    tooltip.addEventListener('mouseenter', cancelHide);
    tooltip.addEventListener('mouseleave', scheduleHide);

    document.addEventListener('keydown', event => {
        if (event.key === 'Escape' && tooltip.classList.contains('show')) {
            hideTooltip();
        }
    });

    if (burger) {
        burger.addEventListener('click', hideTooltip);
    }

    document.querySelector('.sidebar-scroll')?.addEventListener('scroll', hideTooltip);
    window.addEventListener('resize', () => {
        if (window.innerWidth <= MOBILE_BREAKPOINT) {
            hideTooltip();
        }
    });
}

function initializeScopeDeletionDialog() {
    document.querySelectorAll('[data-action="delete-scope"]').forEach(button => {
        button.addEventListener('click', () => {
            const dialog = document.getElementById('delete-scope-modal');
            if (!dialog) {
                return;
            }

            const scopeName = button.dataset.deleteName || '';
            const referenceCount = parseInt(button.dataset.referenceCount || '0', 10);
            const isReferenced = referenceCount > 0;

            dialog.querySelector('#delete-scope-modal-name-input').value = scopeName;
            dialog.querySelector('#delete-scope-modal-name-text').textContent = scopeName;
            dialog.querySelector('#delete-scope-modal-blocked-name-text').textContent = scopeName;
            dialog.querySelector('#delete-scope-modal-blocked-count').textContent = referenceCount;
            dialog.querySelector('#delete-scope-modal-message').hidden = isReferenced;
            dialog.querySelector('#delete-scope-modal-blocked-message').hidden = !isReferenced;
            dialog.querySelector('#delete-scope-modal-confirm').disabled = isReferenced;
            dialog.setAttribute('aria-describedby', isReferenced ? 'delete-scope-modal-blocked-message' : 'delete-scope-modal-message');

            dialog._modalTrigger = button;
            dialog.showModal();
        });
    });
}

function initializeDialogCloseButtons() {
    document.querySelectorAll('[data-action="close-modal"]').forEach(button => {
        button.addEventListener('click', () => button.closest('dialog').close());
    });
}

function initializeDialogFocusReturn() {
    document.querySelectorAll('dialog.modal').forEach(dialog => {
        dialog.addEventListener('close', () => {
            const trigger = dialog._modalTrigger;
            dialog._modalTrigger = null;
            if (trigger && trigger.isConnected && typeof trigger.focus === 'function') {
                trigger.focus();
            }
        });
    });
}

let liveStatusFrame = null;

function announceStatus(message) {
    const liveRegion = document.getElementById('admin-live-status');
    if (!liveRegion) {
        return;
    }

    if (liveStatusFrame !== null) {
        window.cancelAnimationFrame(liveStatusFrame);
        liveStatusFrame = null;
    }

    liveRegion.textContent = '';
    if (!message) {
        return;
    }

    liveStatusFrame = window.requestAnimationFrame(() => {
        liveStatusFrame = null;
        liveRegion.textContent = message;
    });
}

function initializeCopyButtons() {
    document.querySelectorAll('[data-copy-target]').forEach(button => {
        const originalLabel = (button.dataset.copyOriginalLabel || button.textContent || '').trim();
        if (originalLabel) {
            button.dataset.copyOriginalLabel = originalLabel;
            if (!button.hasAttribute('aria-label')) {
                button.setAttribute('aria-label', originalLabel);
            }
        }

        button.addEventListener('click', () => {
            const target = document.getElementById(button.dataset.copyTarget);
            if (!target) {
                return;
            }

            const textToCopy = target.value !== undefined ? target.value : (target.textContent || '');
            if (!navigator.clipboard || typeof navigator.clipboard.writeText !== 'function') {
                announceStatus('Unable to copy to clipboard');
                return;
            }

            navigator.clipboard.writeText(textToCopy).then(() => {
                const labelToRestore = button.dataset.copyOriginalLabel || originalLabel;
                if (button._copyResetTimer) {
                    window.clearTimeout(button._copyResetTimer);
                }

                button.textContent = 'Copied!';
                announceStatus('Copied to clipboard');

                button._copyResetTimer = window.setTimeout(() => {
                    button._copyResetTimer = null;
                    if (labelToRestore) {
                        button.textContent = labelToRestore;
                    }
                }, 2000);
            }).catch(() => {
                announceStatus('Unable to copy to clipboard');
            });
        });
    });
}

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
    const sideUser = document.querySelector('.side-user');

    function isMobileViewport() {
        return window.innerWidth <= MOBILE_BREAKPOINT;
    }

    function syncSideUserFocusability(focusable) {
        if (!sideUser) {
            return;
        }

        if (focusable) {
            sideUser.setAttribute('tabindex', '0');
        } else {
            if (document.activeElement === sideUser) {
                sideUser.blur();
            }
            sideUser.removeAttribute('tabindex');
        }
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
            syncSideUserFocusability(false);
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
        syncSideUserFocusability(!expanded);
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

function addDescribedByToken(element, token) {
    if (!element || !token) {
        return;
    }

    const existing = (element.getAttribute('aria-describedby') || '')
        .split(/\s+/)
        .filter(Boolean);
    if (!existing.includes(token)) {
        existing.push(token);
        element.setAttribute('aria-describedby', existing.join(' '));
    }
}

function removeDescribedByToken(element, token) {
    if (!element || !token || !element.hasAttribute('aria-describedby')) {
        return;
    }

    const remaining = (element.getAttribute('aria-describedby') || '')
        .split(/\s+/)
        .filter(id => id && id !== token);
    if (remaining.length > 0) {
        element.setAttribute('aria-describedby', remaining.join(' '));
    } else {
        element.removeAttribute('aria-describedby');
    }
}

function initializeTooltips(burger) {
    const tooltipId = 'sidebar-tooltip';
    const hideDelayMs = 120;
    const viewportMargin = 8;
    const tooltip = document.createElement('div');
    tooltip.id = tooltipId;
    tooltip.className = 'tip';
    tooltip.setAttribute('role', 'tooltip');
    document.body.appendChild(tooltip);

    let tooltipTarget = null;
    let hideTimer = null;

    function isCollapsedSidebarTrigger(element) {
        if (element.dataset.tipScope === 'collapsed-sidebar') {
            return true;
        }
        return !element.dataset.tipScope && Boolean(element.closest('#sidebar'));
    }

    function cancelHide() {
        if (hideTimer !== null) {
            window.clearTimeout(hideTimer);
            hideTimer = null;
        }
    }

    function setDescribedBy(element) {
        addDescribedByToken(element, tooltipId);
    }

    function clearDescribedBy(element) {
        removeDescribedByToken(element, tooltipId);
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

    function clamp(value, min, max) {
        return Math.min(Math.max(value, min), Math.max(min, max));
    }

    function positionTooltip(target, sidebarOnly) {
        const targetBounds = target.getBoundingClientRect();
        const tooltipWidth = tooltip.offsetWidth;
        const tooltipHeight = tooltip.offsetHeight;
        const viewportWidth = window.innerWidth || document.documentElement.clientWidth || 0;
        const viewportHeight = window.innerHeight || document.documentElement.clientHeight || 0;

        let left;
        let top;
        let placement;

        if (sidebarOnly) {
            placement = 'right';
            left = targetBounds.right + 8;
            top = targetBounds.top + targetBounds.height / 2 - tooltipHeight / 2;
        } else {
            placement = 'top';
            top = targetBounds.top - tooltipHeight - 8;
            if (top < viewportMargin) {
                placement = 'bottom';
                top = targetBounds.bottom + 8;
            }
            left = targetBounds.left + targetBounds.width / 2 - tooltipWidth / 2;
        }

        if (viewportWidth > 0) {
            left = clamp(left, viewportMargin, viewportWidth - tooltipWidth - viewportMargin);
        }
        if (viewportHeight > 0) {
            top = clamp(top, viewportMargin, viewportHeight - tooltipHeight - viewportMargin);
        }

        tooltip.dataset.placement = placement;
        tooltip.style.top = `${top}px`;
        tooltip.style.left = `${left}px`;
    }

    function showTooltip(target) {
        if (!target.dataset.tip) {
            return;
        }

        const sidebarOnly = isCollapsedSidebarTrigger(target);
        if (sidebarOnly && (!document.body.classList.contains('collapsed') || window.innerWidth <= MOBILE_BREAKPOINT)) {
            return;
        }

        cancelHide();
        if (tooltipTarget && tooltipTarget !== target) {
            clearDescribedBy(tooltipTarget);
        }

        tooltipTarget = target;
        tooltip.textContent = target.dataset.tip;
        setDescribedBy(target);

        positionTooltip(target, sidebarOnly);
        tooltip.classList.add('show');
    }

    document.querySelectorAll('[data-tip]').forEach(element => {
        let wasOpenOnPointerDown = false;

        element.addEventListener('mouseenter', () => showTooltip(element));
        element.addEventListener('mouseleave', scheduleHide);
        element.addEventListener('focus', () => showTooltip(element));
        element.addEventListener('blur', hideTooltip);

        if (!isCollapsedSidebarTrigger(element)) {
            element.addEventListener('pointerdown', () => {
                wasOpenOnPointerDown = tooltipTarget === element && tooltip.classList.contains('show');
            });

            element.addEventListener('click', event => {
                const isOpenForElement = tooltipTarget === element && tooltip.classList.contains('show');
                if (event.detail === 0) {
                    if (isOpenForElement) {
                        hideTooltip();
                    } else {
                        showTooltip(element);
                    }
                } else if (wasOpenOnPointerDown) {
                    hideTooltip();
                } else {
                    showTooltip(element);
                }
                wasOpenOnPointerDown = false;
            });
        }
    });

    tooltip.addEventListener('mouseenter', cancelHide);
    tooltip.addEventListener('mouseleave', scheduleHide);

    document.addEventListener('click', event => {
        if (!tooltip.classList.contains('show') || !tooltipTarget) {
            return;
        }
        if (tooltip.contains(event.target) || tooltipTarget.contains(event.target)) {
            return;
        }
        hideTooltip();
    });

    document.addEventListener('keydown', event => {
        if (event.key === 'Escape' && tooltip.classList.contains('show')) {
            hideTooltip();
        }
    });

    if (burger) {
        burger.addEventListener('click', hideTooltip);
    }

    let lastViewportWidth = window.innerWidth;
    let lastViewportHeight = window.innerHeight;

    document.querySelector('.sidebar-scroll')?.addEventListener('scroll', hideTooltip);
    window.addEventListener('scroll', hideTooltip, {passive: true});
    window.addEventListener('resize', () => {
        if (window.innerWidth !== lastViewportWidth || window.innerHeight !== lastViewportHeight) {
            lastViewportWidth = window.innerWidth;
            lastViewportHeight = window.innerHeight;
            hideTooltip();
        }
    });
}

function initializeGuardedDeleteDialog({
    triggerSelector,
    modalId,
    isBlocked = (_button, referenceCount) => referenceCount > 0,
    blockedConfirmMode = 'disable'
} = {}) {
    if (!triggerSelector || !modalId) {
        return;
    }

    document.querySelectorAll(triggerSelector).forEach(button => {
        button.addEventListener('click', () => {
            const dialog = document.getElementById(modalId);
            if (!dialog) {
                return;
            }

            const itemName = button.getAttribute('data-delete-name') || '';
            const referenceCount = parseInt(button.getAttribute('data-reference-count') || '0', 10) || 0;
            const blocked = Boolean(isBlocked(button, referenceCount));

            const nameInput = dialog.querySelector(`#${modalId}-name-input`);
            const nameText = dialog.querySelector(`#${modalId}-name-text`);
            const blockedNameText = dialog.querySelector(`#${modalId}-blocked-name-text`);
            const blockedCount = dialog.querySelector(`#${modalId}-blocked-count`);
            const confirmMessage = dialog.querySelector(`#${modalId}-message`);
            const blockedMessage = dialog.querySelector(`#${modalId}-blocked-message`);
            const confirmButton = dialog.querySelector(`#${modalId}-confirm`);

            if (nameInput) {
                nameInput.value = itemName;
            }
            if (nameText) {
                nameText.textContent = itemName;
            }
            if (blockedNameText) {
                blockedNameText.textContent = itemName;
            }
            if (blockedCount) {
                blockedCount.textContent = referenceCount;
            }
            if (confirmMessage) {
                confirmMessage.hidden = blocked;
            }
            if (blockedMessage) {
                blockedMessage.hidden = !blocked;
            }
            if (confirmButton) {
                if (blockedConfirmMode === 'hide') {
                    confirmButton.style.display = blocked ? 'none' : '';
                } else {
                    confirmButton.disabled = blocked;
                }
            }

            dialog.setAttribute('aria-describedby', blocked ? `${modalId}-blocked-message` : `${modalId}-message`);

            dialog._modalTrigger = button;
            if (typeof dialog.showModal === 'function') {
                dialog.showModal();
            }
        });
    });
}

function initializeScopeDeletionDialog() {
    initializeGuardedDeleteDialog({
        triggerSelector: '[data-action="delete-scope"]',
        modalId: 'delete-scope-modal',
        isBlocked: (_button, referenceCount) => referenceCount > 0,
        blockedConfirmMode: 'disable'
    });
}

function initializeDialogCloseButtons() {
    document.querySelectorAll('[data-action="close-modal"]').forEach(button => {
        button.addEventListener('click', () => {
            const dialog = button.closest('dialog');
            if (dialog && typeof dialog.close === 'function') {
                dialog.close();
            }
        });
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

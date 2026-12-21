document.addEventListener('DOMContentLoaded', () => {
    initializeGuardedDeleteDialog({
        triggerSelector: '[data-action="delete-resource"]',
        modalId: 'delete-resource-modal',
        isBlocked: (button, referenceCount) =>
            referenceCount > 0 || button.getAttribute('data-non-editable') === 'true',
        blockedConfirmMode: 'hide'
    });
});

document.addEventListener('DOMContentLoaded', () => {
    document.querySelectorAll('[data-action="open-modal"]').forEach(button => {
        button.addEventListener('click', () => {
            const modal = document.getElementById(button.dataset.modal);
            if (!modal) {
                return;
            }

            const input = modal.querySelector('#revoke-secret-id-input');
            if (input && button.dataset.secretId) {
                input.value = button.dataset.secretId;
            }

            const confirmInput = modal.querySelector('.confirm-input');
            const submitButton = modal.querySelector('[data-confirm-submit]');
            if (confirmInput && submitButton) {
                confirmInput.value = '';
                submitButton.disabled = true;
            }

            modal._modalTrigger = button;
            modal.showModal();
        });
    });

    document.querySelectorAll('.confirm-input').forEach(input => {
        input.addEventListener('input', () => {
            const dialog = input.closest('dialog');
            const submitButton = dialog?.querySelector('[data-confirm-submit]');
            if (!submitButton) {
                return;
            }

            submitButton.disabled = input.value.trim() !== input.dataset.confirmWord;
        });
    });

    wireQueryStringTabs(document.getElementById('api-resource-editor-tabs'), 'basics');
});

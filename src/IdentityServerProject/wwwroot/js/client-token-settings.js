document.addEventListener('DOMContentLoaded', function () {
    const checkbox = document.getElementById('allow-offline-access');
    const panel = document.getElementById('refresh-token-settings');

    function togglePanel(announce) {
        if (!checkbox || !panel) {
            return;
        }
        const isVisible = checkbox.checked;
        panel.style.display = isVisible ? 'block' : 'none';

        if (announce && typeof announceStatus === 'function') {
            announceStatus(isVisible
                ? 'Refresh token settings shown.'
                : 'Refresh token settings hidden.');
        }
    }

    if (checkbox && panel) {
        checkbox.addEventListener('change', function () {
            togglePanel(true);
        });
        togglePanel(false);
    }
});

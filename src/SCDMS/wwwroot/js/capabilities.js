(() => {
    'use strict';

    const toggle = document.getElementById('scdb-capabilities-toggle');
    const dialog = document.getElementById('scdb-capabilities-dialog');
    if (!toggle || !dialog) {
        return;
    }

    const summary = document.getElementById('scdb-capabilities-summary');
    const status = document.getElementById('scdb-capabilities-status');
    const meta = document.getElementById('scdb-capabilities-meta');
    const list = document.getElementById('scdb-capabilities-list');
    const closeButton = document.getElementById('scdb-capabilities-close');
    const doneButton = document.getElementById('scdb-capabilities-done');
    const refreshButton = document.getElementById('scdb-capabilities-refresh');

    function textElement(tagName, className, text) {
        const element = document.createElement(tagName);
        if (className) {
            element.className = className;
        }
        if (text !== undefined && text !== null) {
            element.textContent = String(text);
        }
        return element;
    }

    function addMeta(label, value) {
        meta.appendChild(textElement('dt', '', label));
        meta.appendChild(textElement('dd', 'scdb-mono', value));
    }

    function featureState(feature) {
        if (feature.isOffered) {
            return { label: 'Ready', tone: 'ready' };
        }
        if (feature.studio === 'Unavailable') {
            return { label: 'Not in studio', tone: 'unavailable' };
        }
        if (feature.engine === 'Unknown') {
            return { label: 'Engine unknown', tone: 'unknown' };
        }
        if (feature.engine === 'Limited' || feature.studio === 'Limited') {
            return { label: 'Limited', tone: 'limited' };
        }
        return { label: 'Unavailable', tone: 'unavailable' };
    }

    function renderFeature(feature) {
        const state = featureState(feature);
        const card = textElement('article', `scdb-capability scdb-capability--${state.tone}`);
        const header = textElement('div', 'scdb-capability__header');
        header.appendChild(textElement('code', 'scdb-capability__id scdb-mono', feature.id));

        const badge = textElement('span', `scdb-capability__state scdb-capability__state--${state.tone}`, state.label);
        header.appendChild(badge);
        card.appendChild(header);

        const states = textElement(
            'p',
            'scdb-capability__states',
            `Engine: ${feature.engine} · Studio: ${feature.studio}`);
        card.appendChild(states);

        if (feature.reason) {
            card.appendChild(textElement('p', 'scdb-capability__reason', feature.reason));
        }

        return card;
    }

    function render(contract) {
        list.replaceChildren();
        meta.replaceChildren();
        meta.hidden = !contract.connected;

        if (!contract.connected) {
            summary.textContent = 'Not connected';
            status.textContent = 'Connect to a database to inspect its engine and studio capabilities.';
            return;
        }

        summary.textContent = `${contract.connection.target} · ${contract.connection.mode}`;
        status.textContent = contract.connection.readOnly
            ? 'Connected with read-only protection.'
            : 'Connected with write access.';

        addMeta('Engine', `SharpCoreDB ${contract.engine.version}`);
        addMeta('Studio', `SCDMS ${contract.engine.studioVersion}`);
        addMeta('Protocol', contract.connection.protocol);
        addMeta('Storage', contract.connection.storageMode);
        if (contract.connection.sqlDialect) {
            addMeta('SQL dialect', contract.connection.sqlDialect);
        }
        if (contract.connection.sqliteRowIdMode) {
            addMeta('SQLite rowid', contract.connection.sqliteRowIdMode);
        }
        if (contract.connection.concurrencyMode) {
            addMeta('Concurrency', contract.connection.concurrencyMode);
        }
        addMeta('Access', contract.connection.readOnly ? 'Read-only' : 'Read/write');

        contract.features.forEach(feature => list.appendChild(renderFeature(feature)));
    }

    async function load() {
        refreshButton.disabled = true;
        status.textContent = 'Reading the current connection…';
        try {
            const response = await fetch('/api/session/capabilities', {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                throw new Error(`Capability request failed (${response.status}).`);
            }

            render(await response.json());
        } catch (error) {
            list.replaceChildren();
            meta.hidden = true;
            summary.textContent = 'Capabilities unavailable';
            status.textContent = error instanceof Error ? error.message : 'Capability request failed.';
        } finally {
            refreshButton.disabled = false;
        }
    }

    function close() {
        if (dialog.open) {
            dialog.close();
        }
    }

    toggle.addEventListener('click', () => {
        dialog.showModal();
        void load();
    });
    closeButton.addEventListener('click', close);
    doneButton.addEventListener('click', close);
    refreshButton.addEventListener('click', load);
    dialog.addEventListener('click', event => {
        if (event.target === dialog) {
            close();
        }
    });
})();

(() => {
    'use strict';

    const editor = document.getElementById('scdb-sql-editor');
    const runButton = document.getElementById('studio-run');
    const cancelButton = document.getElementById('studio-cancel');
    const parametersInput = document.getElementById('studio-parameters');
    const results = document.getElementById('studio-results');
    const executionStatus = document.getElementById('studio-execution-status');
    const statusMessage = document.getElementById('studio-status-message');
    const tableList = document.getElementById('studio-table-list');
    const objectFilter = document.getElementById('studio-object-filter');
    const themeToggle = document.getElementById('studio-theme-toggle');
    const transactionState = document.getElementById('studio-tx-state');
    const transactionBegin = document.getElementById('studio-tx-begin');
    const transactionCommit = document.getElementById('studio-tx-commit');
    const transactionRollback = document.getElementById('studio-tx-rollback');
    const workspaceElement = document.querySelector('.studio-workspace');
    const queryTabs = document.getElementById('studio-query-tabs');
    const newTabButton = document.getElementById('studio-new-tab');
    const sidebarTitle = document.getElementById('studio-sidebar-title');
    const sidebarCount = document.getElementById('studio-sidebar-count');
    const sidebarTabs = Array.from(document.querySelectorAll('[data-studio-pane-target]'));
    const sidebarPanes = Array.from(document.querySelectorAll('[data-studio-pane]'));
    const savedList = document.getElementById('studio-saved-list');
    const historyList = document.getElementById('studio-history-list');
    const saveQueryButton = document.getElementById('studio-save-query');
    const refreshWorkspaceButton = document.getElementById('studio-refresh-workspace');
    const connectionSelect = document.getElementById('studio-connection-select');
    const connectionClose = document.getElementById('studio-connection-close');
    const safeModeToggle = document.getElementById('studio-safe-mode-toggle');
    const paletteDialog = document.getElementById('studio-command-palette');
    const paletteInput = document.getElementById('studio-command-input');
    const paletteList = document.getElementById('studio-command-list');
    const paletteButton = document.getElementById('studio-open-palette');
    const inspector = document.getElementById('studio-inspector');
    const inspectorBody = document.getElementById('studio-inspector-body');
    const inspectorClose = document.getElementById('studio-inspector-close');
    const dataWorkspace = document.getElementById('studio-data-workspace');
    const dataTableSelect = document.getElementById('studio-data-table');
    const dataLimitSelect = document.getElementById('studio-data-limit');
    const dataRefreshButton = document.getElementById('studio-data-refresh');
    const dataSaveButton = document.getElementById('studio-data-save');
    const dataDiscardButton = document.getElementById('studio-data-discard');
    const dataMode = document.getElementById('studio-data-mode');
    const dataStatus = document.getElementById('studio-data-status');
    const dataGrid = document.getElementById('studio-data-grid');
    const dataCaption = document.getElementById('studio-data-caption');
    const dataMeta = document.getElementById('studio-data-meta');
    const dataNote = document.getElementById('studio-data-note');
    const modeButtons = Array.from(document.querySelectorAll('[data-studio-mode-target]'));

    if (!editor || !runButton || !cancelButton || !results || !executionStatus) {
        return;
    }

    const ANTIFORGERY_SELECTOR = "meta[name='scdb-request-verification-token']";
    const antiforgeryToken = document
        .querySelector(ANTIFORGERY_SELECTOR)
        ?.getAttribute('content') || '';
    const terminalStatuses = new Set(['Succeeded', 'Failed', 'Cancelled']);
    const targetKey = workspaceElement?.dataset.studioTargetKey || 'default';
    const tabsStorageKey = `scdb-studio-tabs:${targetKey}`;
    const rowHeight = 24;
    const virtualThreshold = 120;
    let currentExecutionId = null;
    let eventSource = null;
    let pollTimer = null;
    let finished = true;
    let tabs = [];
    let activeTabId = null;
    let workspaceState = { savedQueries: [], history: [] };
    let activePane = 'objects';
    let tabSaveTimer = null;
    let connectionDescriptors = [];
    let catalogObjects = [];
    let selectedTableName = null;
    let studioMode = 'query';
    let dataPage = null;
    let dataRequestId = 0;
    let stagedChanges = [];
    let dataDirty = false;
    let paletteCommands = [];
    let paletteFiltered = [];
    let paletteIndex = 0;

    function element(tag, className, text) {
        const node = document.createElement(tag);
        if (className) {
            node.className = className;
        }
        if (text !== undefined && text !== null) {
            node.textContent = String(text);
        }
        return node;
    }

    function setStatus(text, tone) {
        executionStatus.textContent = text;
        executionStatus.dataset.tone = tone || 'neutral';
        statusMessage.textContent = text;
    }

    function setRunning(running) {
        runButton.disabled = running;
        cancelButton.hidden = !running;
        cancelButton.disabled = !running;
    }

    let tabIdSequence = 0;

    function createTabId() {
        if (typeof crypto?.randomUUID === 'function') {
            return crypto.randomUUID();
        }
        if (typeof crypto?.getRandomValues === 'function') {
            const bytes = new Uint8Array(16);
            crypto.getRandomValues(bytes);
            return `tab-${Date.now()}-${Array.from(bytes, value => value.toString(16).padStart(2, '0')).join('')}`;
        }
        tabIdSequence += 1;
        return `tab-${Date.now()}-${tabIdSequence}`;
    }

    function createTabData(sql, title, parameters) {
        return {
            id: createTabId(),
            title: title || `Query ${tabs.length + 1}`,
            sql: typeof sql === 'string' ? sql : '',
            parameters: typeof parameters === 'string' ? parameters : '',
            snapshot: null
        };
    }

    function currentTab() {
        return tabs.find(tab => tab.id === activeTabId) || null;
    }

    function captureActiveTab() {
        const tab = currentTab();
        if (tab) {
            tab.sql = editor.value;
            tab.parameters = parametersInput ? parametersInput.value : '';
        }
    }

    function persistTabs() {
        try {
            localStorage.setItem(tabsStorageKey, JSON.stringify({
                activeTabId,
                tabs: tabs.map(tab => ({
                    id: tab.id,
                    title: tab.title,
                    sql: tab.sql,
                    parameters: tab.parameters
                }))
            }));
        } catch {
            // Private browsing or a full storage quota must not break query editing.
        }
    }

    function schedulePersist() {
        if (tabSaveTimer) {
            clearTimeout(tabSaveTimer);
        }
        tabSaveTimer = setTimeout(() => {
            tabSaveTimer = null;
            captureActiveTab();
            persistTabs();
        }, 250);
    }

    function syncEditorValue(value) {
        if (window.SharpCoreDBSqlEditor && typeof window.SharpCoreDBSqlEditor.setValue === 'function') {
            window.SharpCoreDBSqlEditor.setValue(value);
        }
    }

    function renderEmptyResults() {
        results.replaceChildren();
        const empty = element('div', 'studio-empty');
        empty.appendChild(element('strong', '', 'No execution yet'));
        empty.appendChild(element('span', '', 'Run a statement to receive typed results from SharpCoreDB.'));
        results.appendChild(empty);
    }

    function renderTabs() {
        if (!queryTabs) {
            return;
        }

        queryTabs.replaceChildren();
        tabs.forEach(tab => {
            const active = tab.id === activeTabId;
            const button = element('div', `studio-tab${active ? ' studio-tab--active' : ''}`);
            button.dataset.tabId = tab.id;
            button.setAttribute('role', 'tab');
            button.setAttribute('aria-selected', active ? 'true' : 'false');
            button.tabIndex = active ? 0 : -1;
            button.appendChild(element('span', 'studio-tab__title', tab.title));
            const close = element('button', 'studio-tab__close', '×');
            close.type = 'button';
            close.dataset.closeTab = tab.id;
            close.title = 'Close query tab';
            close.setAttribute('aria-label', `Close ${tab.title}`);
            button.appendChild(close);
            queryTabs.appendChild(button);
        });
    }

    function activateTab(tab) {
        activeTabId = tab.id;
        editor.value = tab.sql;
        if (parametersInput) {
            parametersInput.value = tab.parameters;
        }
        syncEditorValue(tab.sql);
        renderTabs();
        if (tab.snapshot) {
            renderSnapshot(tab.snapshot);
        } else {
            renderEmptyResults();
            setStatus('Ready', 'neutral');
        }
    }

    function selectTab(tabId) {
        if (tabId === activeTabId) {
            return;
        }
        if (!finished) {
            setStatus('Cancel or finish the running execution before switching tabs.', 'warning');
            return;
        }
        const tab = tabs.find(item => item.id === tabId);
        if (!tab) {
            return;
        }
        captureActiveTab();
        activateTab(tab);
        persistTabs();
        editor.focus();
    }

    function addTab(sql, title, parameters) {
        if (!finished) {
            setStatus('Cancel or finish the running execution before adding a tab.', 'warning');
            return;
        }
        captureActiveTab();
        const tab = createTabData(sql ?? '', title, parameters ?? '');
        tabs.push(tab);
        activateTab(tab);
        persistTabs();
        editor.focus();
    }

    function closeTab(tabId) {
        if (!finished) {
            setStatus('Cancel or finish the running execution before closing a tab.', 'warning');
            return;
        }
        const index = tabs.findIndex(tab => tab.id === tabId);
        if (index < 0) {
            return;
        }
        tabs.splice(index, 1);
        if (tabs.length === 0) {
            tabs.push(createTabData('', 'Query 1'));
        }
        const next = tabs[Math.min(index, tabs.length - 1)];
        activateTab(next);
        persistTabs();
    }

    function renameTab(tabId) {
        const tab = tabs.find(item => item.id === tabId);
        if (!tab) {
            return;
        }
        const name = window.prompt('Query tab name', tab.title);
        if (name === null) {
            return;
        }
        tab.title = name.trim() || tab.title;
        renderTabs();
        persistTabs();
    }

    function initializeTabs() {
        let stored = null;
        try {
            stored = JSON.parse(localStorage.getItem(tabsStorageKey) || 'null');
        } catch {
            stored = null;
        }

        let rawTabs = [];
        if (stored && Array.isArray(stored.tabs)) {
            rawTabs = stored.tabs;
        } else if (Array.isArray(stored)) {
            rawTabs = stored;
        }
        tabs = rawTabs
            .filter(tab => tab && typeof tab.id === 'string' && typeof tab.sql === 'string')
            .map(tab => ({
                id: tab.id,
                title: typeof tab.title === 'string' && tab.title.trim() ? tab.title : 'Query',
                sql: tab.sql,
                parameters: typeof tab.parameters === 'string' ? tab.parameters : '',
                snapshot: null
            }));

        if (tabs.length === 0) {
            tabs = [createTabData(editor.value, 'Query 1')];
        }

        const requested = stored && typeof stored.activeTabId === 'string'
            ? stored.activeTabId
            : null;
        activeTabId = tabs.some(tab => tab.id === requested) ? requested : tabs[0].id;
        activateTab(currentTab());
        persistTabs();
    }

    function updateTransaction(payload) {
        if (!transactionState || !transactionBegin || !transactionCommit || !transactionRollback) {
            return;
        }
        const active = payload?.active === true;
        const supported = payload?.supported === true;
        transactionState.dataset.active = active ? 'true' : 'false';
        transactionState.title = payload?.reason || '';
        let transactionLabel = 'Transactions unavailable';
        if (active) {
            transactionLabel = `TXN · ${payload.transaction?.connectionMode ?? 'active'}`;
        } else if (supported) {
            transactionLabel = 'No transaction';
        }
        transactionState.textContent = transactionLabel;
        transactionBegin.disabled = active || !supported;
        transactionCommit.disabled = !active;
        transactionRollback.disabled = !active;
    }

    async function loadTransaction() {
        try {
            const response = await fetch('/api/transactions', {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (response.ok) {
                updateTransaction(await response.json());
            }
        } catch {
            // Transaction state is best-effort during shell startup.
        }
    }

    async function transactionAction(method, path, label) {
        if (!antiforgeryToken) {
            setStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }
        if (transactionBegin) transactionBegin.disabled = true;
        if (transactionCommit) transactionCommit.disabled = true;
        if (transactionRollback) transactionRollback.disabled = true;
        try {
            const response = await fetch(path, {
                method,
                credentials: 'same-origin',
                headers: {
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            updateTransaction(await response.json());
            setStatus(label, 'neutral');
        } catch (error) {
            setStatus(error instanceof Error ? error.message : `${label} failed.`, 'error');
            await loadTransaction();
        }
    }

    function switchPane(pane) {
        activePane = pane;
        sidebarTabs.forEach(button => {
            const active = button.dataset.studioPaneTarget === pane;
            button.classList.toggle('studio-sidebar-tab--active', active);
            button.setAttribute('aria-selected', active ? 'true' : 'false');
        });
        sidebarPanes.forEach(panel => {
            panel.hidden = panel.dataset.studioPane !== pane;
        });
        updateSidebarHeader();
        if (pane === 'saved' || pane === 'history') {
            void loadWorkspace();
        }
    }

    function updateSidebarHeader() {
        const counts = {
            objects: tableList ? tableList.children.length : 0,
            saved: workspaceState.savedQueries.length,
            history: workspaceState.history.length
        };
        if (sidebarTitle) {
            sidebarTitle.textContent = activePane[0].toUpperCase() + activePane.slice(1);
        }
        if (sidebarCount) {
            sidebarCount.textContent = String(counts[activePane] || 0);
        }
    }

    function workspaceEmpty(list, text) {
        const item = element('li', 'studio-workspace-item');
        const message = element('small', '', text);
        message.style.padding = '7px 12px';
        item.appendChild(message);
        list.appendChild(item);
    }

    function formatWhen(value) {
        const date = new Date(value);
        return Number.isNaN(date.getTime())
            ? ''
            : date.toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
    }

    function renderWorkspace() {
        if (savedList) {
            savedList.replaceChildren();
            if (workspaceState.savedQueries.length === 0) {
                workspaceEmpty(savedList, 'No saved queries for this connection.');
            }
            workspaceState.savedQueries.forEach(query => {
                const item = element('li', 'studio-workspace-item');
                const load = element('button', 'studio-workspace-item__load');
                load.type = 'button';
                load.dataset.savedId = query.id;
                load.title = query.sql;
                load.appendChild(element('strong', '', query.name));
                load.appendChild(element('small', '', formatWhen(query.lastUsedUtc) || 'Saved query'));
                const remove = element('button', 'studio-workspace-item__delete', '×');
                remove.type = 'button';
                remove.dataset.deleteSavedId = query.id;
                remove.title = 'Delete saved query';
                remove.setAttribute('aria-label', `Delete ${query.name}`);
                item.appendChild(load);
                item.appendChild(remove);
                savedList.appendChild(item);
            });
        }

        if (historyList) {
            historyList.replaceChildren();
            if (workspaceState.history.length === 0) {
                workspaceEmpty(historyList, 'No query history for this connection.');
            }
            workspaceState.history.forEach(entry => {
                const item = element('li', 'studio-workspace-item');
                const load = element('button', 'studio-workspace-item__load');
                load.type = 'button';
                load.dataset.historyId = entry.id;
                load.title = entry.sql || entry.sqlPreview;
                const status = entry.succeeded ? 'ok' : 'failed';
                load.appendChild(element('strong', '', entry.sqlPreview));
                load.appendChild(element('small', '', `${status} · ${formatWhen(entry.executedAtUtc)}`));
                item.appendChild(load);
                historyList.appendChild(item);
            });
        }

        updateSidebarHeader();
    }

    function renderConnections(payload) {
        if (!connectionSelect) {
            return;
        }

        const connections = payload && Array.isArray(payload.connections) ? payload.connections : [];
        const activeId = payload?.activeConnectionId || '';
        connectionDescriptors = connections;
        connectionSelect.replaceChildren();
        connections.forEach(connection => {
            const option = document.createElement('option');
            option.value = connection.id;
            option.textContent = `${connection.name} · ${connection.connectionMode === 1 ? 'Server' : 'Local'}`;
            const features = Array.isArray(connection.capabilities?.features) ? connection.capabilities.features : [];
            const offered = features.filter(feature => feature.isOffered === true).length;
            option.title = `${connection.displayTarget}\n${offered}/${features.length} capabilities offered${connection.localReadOnly ? '\nRead-only' : ''}${connection.safeModeEnabled ? '\nSafe Mode on' : '\nSafe Mode off'}`;
            connectionSelect.appendChild(option);
        });
        connectionSelect.value = activeId;
        if (connectionClose) {
            connectionClose.disabled = !activeId;
        }

        const active = connections.find(connection => connection.id === activeId);
        const target = document.querySelector('.studio-header__target');
        if (active && target) {
            target.textContent = active.displayTarget;
            target.title = active.displayTarget;
        }
        if (safeModeToggle) {
            const safe = active?.safeModeEnabled === true;
            safeModeToggle.disabled = !active;
            safeModeToggle.dataset.enabled = safe ? 'true' : 'false';
            safeModeToggle.textContent = safe ? 'Safe Mode: On' : 'Safe Mode: Off';
            safeModeToggle.title = safe
                ? 'Safe Mode is on. Destructive SQL requires confirmation.'
                : 'Safe Mode is off. Destructive SQL runs without confirmation.';
        }
    }

    async function loadConnections() {
        try {
            const response = await fetch('/api/connections', {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            renderConnections(await response.json());
        } catch (error) {
            setStatus(error instanceof Error ? error.message : 'Could not load connections.', 'error');
        }
    }

    async function activateConnection(id) {
        if (!id || !antiforgeryToken) {
            return;
        }
        connectionSelect.disabled = true;
        setStatus('Switching connection…', 'working');
        try {
            const response = await fetch(`/api/connections/${encodeURIComponent(id)}/activate`, {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            window.location.reload();
        } catch (error) {
            connectionSelect.disabled = false;
            setStatus(error instanceof Error ? error.message : 'Could not switch connection.', 'error');
            await loadConnections();
        }
    }

    async function closeActiveConnection() {
        const id = connectionSelect?.value;
        if (!id || !antiforgeryToken) {
            return;
        }
        connectionClose.disabled = true;
        setStatus('Closing connection…', 'working');
        try {
            const response = await fetch(`/api/connections/${encodeURIComponent(id)}`, {
                method: 'DELETE',
                credentials: 'same-origin',
                headers: {
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            window.location.reload();
        } catch (error) {
            connectionClose.disabled = false;
            setStatus(error instanceof Error ? error.message : 'Could not close connection.', 'error');
            await loadConnections();
        }
    }

    async function toggleSafeMode() {
        const id = connectionSelect?.value;
        if (!id || !antiforgeryToken || !safeModeToggle) {
            return;
        }
        const enabled = safeModeToggle.dataset.enabled !== 'true';
        safeModeToggle.disabled = true;
        try {
            const response = await fetch(`/api/connections/${encodeURIComponent(id)}/safe-mode`, {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                    'Content-Type': 'application/json',
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify({ enabled })
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            await loadConnections();
            setStatus(enabled ? 'Safe Mode enabled.' : 'Safe Mode disabled.', 'neutral');
        } catch (error) {
            setStatus(error instanceof Error ? error.message : 'Could not update Safe Mode.', 'error');
        } finally {
            if (safeModeToggle) {
                safeModeToggle.disabled = false;
            }
        }
    }

    function selectTabByOffset(offset) {
        if (tabs.length < 2) {
            return;
        }
        const index = tabs.findIndex(tab => tab.id === activeTabId);
        const next = (index + offset + tabs.length) % tabs.length;
        selectTab(tabs[next].id);
    }

    function buildPaletteCommands() {
        const commands = [
            { label: 'Run Query', hint: 'F5', action: () => run() },
            { label: 'New Query Tab', hint: 'Ctrl+T', action: () => addTab('', null, '') },
            { label: 'Rename Current Tab', hint: '', action: () => renameTab(activeTabId) },
            { label: 'Close Current Tab', hint: '', action: () => closeTab(activeTabId) },
            { label: 'Save Current Query', hint: 'Ctrl+S', action: () => saveCurrentQuery() },
            { label: 'Focus SQL Editor', hint: '', action: () => editor.focus() },
            { label: 'Focus Parameters', hint: '', action: () => parametersInput?.focus() },
            { label: 'Toggle Safe Mode', hint: '', action: () => toggleSafeMode() },
            { label: 'Next Query Tab', hint: 'Ctrl+PageDown', action: () => selectTabByOffset(1) },
            { label: 'Previous Query Tab', hint: 'Ctrl+PageUp', action: () => selectTabByOffset(-1) },
            { label: 'Show Objects', hint: '', action: () => switchPane('objects') },
            { label: 'Show Saved Queries', hint: '', action: () => switchPane('saved') },
            { label: 'Show Query History', hint: '', action: () => switchPane('history') },
            { label: 'Show Data Preview', hint: 'Read-only', action: () => setStudioMode('data') },
            { label: 'Show Query Workspace', hint: '', action: () => setStudioMode('query') },
            { label: 'Refresh Workspace', hint: '', action: () => loadWorkspace() },
            { label: 'Show Capabilities', hint: '', action: () => document.getElementById('scdb-capabilities-toggle')?.click() },
            { label: 'Open Classic UI', hint: '', action: () => { window.location.href = '/'; } }
        ];

        if (!finished) {
            commands.unshift({ label: 'Cancel Execution', hint: '', action: () => cancel() });
        }
        if (themeToggle) {
            commands.push({ label: 'Cycle Theme', hint: '', action: () => themeToggle.click() });
        }
        catalogObjects.forEach(objectInfo => {
            const kindLabel = objectInfo.kind === 'view' ? 'View' : 'Table';
            commands.push(
                {
                    label: `Open ${kindLabel}: ${objectInfo.name}`,
                    hint: kindLabel,
                    action: () => inspectTable(objectInfo.name)
                },
                {
                    label: `Browse Data: ${objectInfo.name}`,
                    hint: 'Read-only',
                    action: () => {
                        selectedTableName = objectInfo.name;
                        setStudioMode('data');
                    }
                }
            );
        });
        workspaceState.savedQueries.forEach(saved => {
            commands.push({
                label: `Open Saved Query: ${saved.name}`,
                hint: 'Saved',
                action: () => openWorkspaceEntry(saved, saved.name)
            });
        });
        workspaceState.history.slice(0, 25).forEach(entry => {
            commands.push({
                label: `Open History: ${entry.sqlPreview}`,
                hint: 'History',
                action: () => openWorkspaceEntry(entry, 'History')
            });
        });
        if (selectedTableName) {
            commands.push({
                label: `Close Inspector: ${selectedTableName}`,
                hint: '',
                action: () => {
                    if (inspector) {
                        inspector.hidden = true;
                    }
                    selectedTableName = null;
                    selectTableButton('');
                }
            });
        }
        connectionDescriptors
            .filter(connection => connection.isActive !== true)
            .forEach(connection => {
                commands.push({
                    label: `Switch Connection: ${connection.name}`,
                    hint: connection.displayTarget,
                    action: () => activateConnection(connection.id)
                });
            });
        return commands;
    }

    function renderPalette() {
        if (!paletteList) {
            return;
        }

        paletteList.replaceChildren();
        if (paletteFiltered.length === 0) {
            paletteList.appendChild(element('li', 'scdb-command-palette__item', 'No matching commands.'));
            return;
        }

        paletteFiltered.forEach((command, index) => {
            const item = element(
                'li',
                `scdb-command-palette__item${index === paletteIndex ? ' scdb-command-palette__item--selected' : ''}`);
            item.setAttribute('role', 'option');
            item.setAttribute('aria-selected', index === paletteIndex ? 'true' : 'false');
            item.appendChild(element('span', 'scdb-command-palette__label', command.label));
            if (command.hint) {
                item.appendChild(element('span', 'scdb-command-palette__hintline', command.hint));
            }
            item.addEventListener('click', () => {
                paletteIndex = index;
                executePaletteItem();
            });
            paletteList.appendChild(item);
        });
    }

    function filterPalette() {
        const query = (paletteInput?.value || '').trim().toLowerCase();
        const terms = query.split(/\s+/).filter(term => term.length > 0);
        paletteFiltered = terms.length > 0
            ? paletteCommands.filter(command => {
                const text = `${command.label} ${command.hint || ''}`.toLowerCase();
                return terms.every(term => text.includes(term));
            })
            : [...paletteCommands];
        paletteIndex = Math.min(paletteIndex, Math.max(0, paletteFiltered.length - 1));
        renderPalette();
    }

    function openPalette() {
        if (!paletteDialog || !paletteInput) {
            return;
        }
        paletteCommands = buildPaletteCommands();
        paletteFiltered = [...paletteCommands];
        paletteIndex = 0;
        paletteInput.value = '';
        renderPalette();
        if (!paletteDialog.open) {
            paletteDialog.showModal();
        }
        paletteInput.focus();
        void refreshPaletteCatalog();
    }

    async function refreshPaletteCatalog() {
        await loadCatalog(false);
        if (paletteDialog?.open) {
            paletteCommands = buildPaletteCommands();
            filterPalette();
        }
    }

    function closePalette() {
        if (paletteDialog?.open) {
            paletteDialog.close();
        }
    }

    function executePaletteItem() {
        const command = paletteFiltered[paletteIndex];
        if (!command) {
            return;
        }
        closePalette();
        setTimeout(() => command.action(), 0);
    }

    function initializePalette() {
        if (!paletteDialog || !paletteInput || !paletteList) {
            return;
        }

        paletteButton?.addEventListener('click', openPalette);
        paletteInput.addEventListener('input', filterPalette);
        paletteInput.addEventListener('keydown', event => {
            if (event.key === 'ArrowDown') {
                event.preventDefault();
                paletteIndex = Math.min(paletteIndex + 1, Math.max(0, paletteFiltered.length - 1));
                renderPalette();
            } else if (event.key === 'ArrowUp') {
                event.preventDefault();
                paletteIndex = Math.max(paletteIndex - 1, 0);
                renderPalette();
            } else if (event.key === 'Home') {
                event.preventDefault();
                paletteIndex = 0;
                renderPalette();
            } else if (event.key === 'End') {
                event.preventDefault();
                paletteIndex = Math.max(0, paletteFiltered.length - 1);
                renderPalette();
            } else if (event.key === 'Enter') {
                event.preventDefault();
                executePaletteItem();
            }
        });
        paletteDialog.addEventListener('click', event => {
            if (event.target === paletteDialog) {
                closePalette();
            }
        });
        paletteDialog.addEventListener('cancel', event => {
            event.preventDefault();
            closePalette();
        });
    }

    async function loadWorkspace() {
        try {
            const response = await fetch('/api/workspace', {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            const payload = await response.json();
            workspaceState = {
                savedQueries: Array.isArray(payload.savedQueries) ? payload.savedQueries : [],
                history: Array.isArray(payload.history) ? payload.history : []
            };
            renderWorkspace();
        } catch (error) {
            setStatus(error instanceof Error ? error.message : 'Could not load the workspace.', 'error');
        }
    }

    function quoteIdentifier(name) {
        return `"${String(name).replaceAll('"', '""')}"`;
    }

    async function loadCatalog(updateTree = true) {
        try {
            const response = await fetch('/api/catalog/objects', {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            const payload = await response.json();
            catalogObjects = Array.isArray(payload) ? payload : [];
            if (updateTree) {
                renderCatalogTree();
            }
        } catch {
            // Open Anything remains usable for commands/saved queries if metadata is unavailable.
        }
    }

    function renderCatalogTree() {
        if (!tableList) {
            return;
        }

        tableList.replaceChildren();
        catalogObjects.forEach(objectInfo => {
            const isView = objectInfo.kind === 'view';
            const item = element('li', '');
            const button = element('button', '');
            button.type = 'button';
            button.dataset.studioTable = objectInfo.name;
            button.title = isView ? `${objectInfo.name} (view)` : objectInfo.name;

            const icon = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
            icon.setAttribute('viewBox', '0 0 14 14');
            icon.setAttribute('aria-hidden', 'true');
            const shape = document.createElementNS('http://www.w3.org/2000/svg', isView ? 'path' : 'rect');
            if (isView) {
                // A view is drawn as an eye-lid arc so the tree distinguishes it from a table at a glance.
                shape.setAttribute('d', 'M1 7s2.4-4 6-4 6 4 6 4-2.4 4-6 4-6-4-6-4Z');
            } else {
                shape.setAttribute('x', '1');
                shape.setAttribute('y', '2');
                shape.setAttribute('width', '12');
                shape.setAttribute('height', '10');
                shape.setAttribute('rx', '1');
            }
            const vertical = document.createElementNS('http://www.w3.org/2000/svg', 'path');
            vertical.setAttribute('d', isView ? 'M4.5 7a1.5 1.5 0 1 0 3 0 1.5 1.5 0 1 0-3 0' : 'M1 5h12M4 2v10');
            icon.appendChild(shape);
            icon.appendChild(vertical);

            button.appendChild(icon);
            button.appendChild(element('span', 'studio-truncate', objectInfo.name));
            if (isView) {
                button.appendChild(element('span', 'studio-tree__kind', 'view'));
            }
            item.appendChild(button);
            tableList.appendChild(item);
        });

        if (selectedTableName && !catalogObjects.some(objectInfo => objectInfo.name === selectedTableName)) {
            selectedTableName = null;
            if (inspector) {
                inspector.hidden = true;
            }
        }
        selectTableButton(selectedTableName);
        syncDataTableOptions();
        if (objectFilter) {
            const query = objectFilter.value.trim().toLowerCase();
            tableList.querySelectorAll('li').forEach(item => {
                item.hidden = query.length > 0 && !item.textContent.toLowerCase().includes(query);
            });
        }
    }

    function selectTableButton(tableName) {
        tableList?.querySelectorAll('button[data-studio-table]').forEach(button => {
            button.classList.toggle('studio-tree__selected', button.dataset.studioTable === tableName);
        });
    }

    function addInspectorAction(label, className, action) {
        const modifier = className ? ` ${className}` : '';
        const button = element('button', `studio-button${modifier}`, label);
        button.type = 'button';
        button.addEventListener('click', action);
        return button;
    }

    function renderInspector(details, focusedColumn) {
        if (!inspector || !inspectorBody) {
            return;
        }
        inspector.hidden = false;
        inspectorBody.replaceChildren();
        const isView = details.kind === 'view' || details.isView === true;
        const title = element('h3', 'studio-inspector__title', details.name);
        if (isView) {
            title.appendChild(element('span', 'studio-tree__kind', 'view'));
        }
        inspectorBody.appendChild(title);
        const primaryKeyColumns = Array.isArray(details.primaryKeyColumns) ? details.primaryKeyColumns : [];
        let keySummary = 'no declared key';
        if (primaryKeyColumns.length > 0) {
            keySummary = `PK: ${primaryKeyColumns.join(', ')}`;
        } else if (details.rowIdColumn) {
            keySummary = `rowid: ${details.rowIdColumn}`;
        }
        inspectorBody.appendChild(element(
            'div',
            'studio-inspector__meta',
            `${isView ? 'view' : 'table'} · ${details.columns?.length ?? 0} columns · ${details.indexes?.length ?? 0} indexes · ${details.triggers?.length ?? 0} triggers · ${keySummary}`));

        if (isView) {
            inspectorBody.appendChild(element(
                'div',
                'studio-inspector__meta',
                details.definition ? 'Definition' : 'Definition is not exposed by the active metadata route.'));
            if (details.definition) {
                inspectorBody.appendChild(element('pre', 'studio-inspector__ddl', details.definition));
            }
        }

        const actions = element('div', 'studio-inspector__actions');
        actions.appendChild(addInspectorAction('Preview 100', 'studio-button--primary', () => previewTable(details.name, 100)));
        actions.appendChild(addInspectorAction('Browse data', '', () => {
            selectedTableName = details.name;
            setStudioMode('data');
        }));
        actions.appendChild(addInspectorAction('Open SELECT', '', () => openTableSelect(details.name)));
        actions.appendChild(addInspectorAction('Count rows', '', () => countTable(details.name)));
        actions.appendChild(addInspectorAction('Open DDL', '', () => openTableDdl(details.name, details.ddl)));
        inspectorBody.appendChild(actions);

        const columns = Array.isArray(details.columns) ? details.columns : [];
        appendColumnTable(inspectorBody, columns, focusedColumn);
        appendCatalogDetails(inspectorBody, details);
        inspectorBody.appendChild(element('pre', 'studio-inspector__ddl', details.ddl || 'No DDL available.'));
    }

    /** Renders the column matrix; extracted so the inspector stays below the complexity budget. */
    function appendColumnTable(inspectorBody, columns, focusedColumn) {
        if (columns.length === 0) {
            inspectorBody.appendChild(element('div', 'studio-inspector__meta', 'No column metadata returned.'));
            return;
        }
        const table = element('table', 'studio-inspector__columns');
        const head = document.createElement('thead');
        const headRow = document.createElement('tr');
        ['Column', 'Type', 'Null', 'Key'].forEach(label => headRow.appendChild(element('th', '', label)));
        head.appendChild(headRow);
        table.appendChild(head);
        const body = document.createElement('tbody');
        columns.forEach(column => {
            const row = document.createElement('tr');
            if (focusedColumn && column.name === focusedColumn) {
                row.className = 'studio-inspector__column--selected';
            }
            const flags = [];
            if (column.isPrimaryKey) flags.push('PK');
            if (column.isUnique) flags.push('UQ');
            if (column.isAutoIncrement) flags.push('AUTO');
            if (column.defaultExpression || column.defaultValue !== null && column.defaultValue !== undefined) {
                flags.push('DEFAULT');
            }
            row.appendChild(element('td', '', column.name));
            row.appendChild(element('td', '', column.dataType));
            row.appendChild(element('td', '', column.isNullable ? 'YES' : 'NO'));
            row.appendChild(element('td', '', flags.join(' ')));
            body.appendChild(row);
        });
        table.appendChild(body);
        inspectorBody.appendChild(table);
    }

    /** Renders indexes, unique constraints, triggers, notable constraints and the materialized flag. */
    function appendCatalogDetails(inspectorBody, details) {
        appendIndexSummary(inspectorBody, details);
        const uniqueConstraints = Array.isArray(details.uniqueConstraints) ? details.uniqueConstraints : [];
        if (uniqueConstraints.length > 0) {
            const formatted = uniqueConstraints.map(constraint => `(${constraint.join(', ')})`).join(', ');
            inspectorBody.appendChild(element('div', 'studio-inspector__meta', `Unique constraints: ${formatted}`));
        }
        if ((details.triggers?.length ?? 0) > 0) {
            inspectorBody.appendChild(element('div', 'studio-inspector__meta', `Triggers: ${details.triggers.join(', ')}`));
        }
        appendConstraintList(inspectorBody, details);
        if (details.isMaterialized) {
            inspectorBody.appendChild(element(
                'div',
                'studio-inspector__meta',
                'Declared CREATE MATERIALIZED VIEW: the engine keeps the definition and re-runs it per query, so no result is cached and there is no REFRESH.'));
        }
        if (details.ddlIsApproximate) {
            inspectorBody.appendChild(element(
                'div',
                'studio-inspector__warning',
                'DDL is approximate: the engine returned no complete CREATE script for this object.'));
        }
    }

    /** Renders the constraints the engine publishes, skipping the ones already shown per column. */
    function appendConstraintList(inspectorBody, details) {
        const constraints = Array.isArray(details.constraints) ? details.constraints : [];
        const notableConstraints = constraints.filter(constraint =>
            constraint.kind !== 'PRIMARY KEY' && constraint.kind !== 'UNIQUE' && constraint.kind !== 'NOT NULL');
        if (notableConstraints.length === 0) {
            return;
        }
        inspectorBody.appendChild(element('div', 'studio-inspector__meta', 'Constraints:'));
        const list = element('ul', 'studio-inspector__constraints');
        notableConstraints.forEach(constraint => {
            list.appendChild(element('li', '', describeConstraint(constraint)));
        });
        inspectorBody.appendChild(list);
    }

    /** Renders the declared indexes with their columns, engine kind and uniqueness (SharpCoreDB 2.3.9+). */
    function appendIndexSummary(inspectorBody, details) {
        const definitions = Array.isArray(details.indexDefinitions) ? details.indexDefinitions : [];
        if (definitions.length > 0) {
            const formatted = definitions.map(describeIndex).join('; ');
            inspectorBody.appendChild(element('div', 'studio-inspector__meta', `Indexes: ${formatted}`));
            return;
        }
        if ((details.indexes?.length ?? 0) > 0) {
            inspectorBody.appendChild(element('div', 'studio-inspector__meta', `Indexes: ${details.indexes.join(', ')}`));
        }
    }

    /** Formats one index definition, e.g. "ix_orders_amount (amount BTREE)". */
    function describeIndex(index) {
        const columns = Array.isArray(index.columns) ? index.columns.join(', ') : '';
        const kind = index.type ? ` ${index.type}` : '';
        const unique = index.isUnique ? ', unique' : '';
        const primary = index.isPrimary ? ', primary key' : '';
        return columns.length > 0
            ? `${index.name} (${columns}${kind}${unique}${primary})`
            : `${index.name}${kind}${unique}${primary}`;
    }

    /**
     * Formats one engine constraint for the inspector: foreign keys keep their target and referential
     * actions, checks keep their expression. Both come from SharpCoreDB 2.3.7 (issue #574).
     */
    function describeConstraint(constraint) {
        const columns = Array.isArray(constraint.columns) ? constraint.columns : [];
        if (constraint.kind === 'FOREIGN KEY') {
            const referencedColumns = Array.isArray(constraint.referencedColumns) ? constraint.referencedColumns : [];
            const actions = [];
            if (constraint.onUpdate && constraint.onUpdate !== 'NO ACTION') {
                actions.push(`ON UPDATE ${constraint.onUpdate}`);
            }
            if (constraint.onDelete && constraint.onDelete !== 'NO ACTION') {
                actions.push(`ON DELETE ${constraint.onDelete}`);
            }
            const clause = [
                `FOREIGN KEY (${columns.join(', ')})`,
                `REFERENCES ${constraint.referencedTable || '?'}(${referencedColumns.join(', ')})`
            ].join(' ');
            return actions.length > 0 ? `${clause} ${actions.join(' ')}` : clause;
        }
        if (constraint.kind === 'CHECK') {
            return `CHECK (${constraint.expression || ''})`;
        }
        return `${constraint.kind} (${columns.join(', ')})`;
    }

    async function inspectTable(tableName, focusedColumn) {
        if (!inspector || !inspectorBody) {
            return;
        }
        selectedTableName = tableName;
        selectTableButton(tableName);
        inspector.hidden = false;
        inspectorBody.replaceChildren(element('div', 'studio-inspector__meta', 'Loading metadata…'));
        try {
            const response = await fetch(`/api/catalog/inspect?name=${encodeURIComponent(tableName)}`, {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            renderInspector(await response.json(), focusedColumn);
        } catch (error) {
            inspectorBody.replaceChildren(element(
                'div',
                'studio-inspector__warning',
                error instanceof Error ? error.message : 'Could not load table metadata.'));
        }
    }

    function openTableSelect(tableName) {
        addTab(`SELECT * FROM ${quoteIdentifier(tableName)};`, `SELECT: ${tableName}`);
    }

    function previewTable(tableName, limit) {
        if (!finished) {
            setStatus('Cancel or finish the running execution before previewing a table.', 'warning');
            return;
        }
        addTab(
            `SELECT * FROM ${quoteIdentifier(tableName)} LIMIT ${Math.max(1, limit)};`,
            `Preview: ${tableName}`);
        setTimeout(() => run(), 0);
    }

    function countTable(tableName) {
        if (!finished) {
            setStatus('Cancel or finish the running execution before counting a table.', 'warning');
            return;
        }
        addTab(`SELECT COUNT(*) AS row_count FROM ${quoteIdentifier(tableName)};`, `Count: ${tableName}`);
        setTimeout(() => run(), 0);
    }

    function openTableDdl(tableName, ddl) {
        if (ddl) {
            addTab(ddl, `DDL: ${tableName}`);
        }
    }

    async function saveCurrentQuery() {
        const tab = currentTab();
        const sql = (editor.value || '').trim();
        if (!tab || !sql) {
            setStatus('Enter SQL before saving a query.', 'warning');
            editor.focus();
            return;
        }
        if (!antiforgeryToken) {
            setStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }

        const name = window.prompt('Save query as', tab.title);
        if (name === null) {
            return;
        }

        try {
            const response = await fetch('/api/workspace/queries', {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                    'Content-Type': 'application/json',
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify({
                    name: name.trim(),
                    sql,
                    parametersJson: parametersInput ? parametersInput.value : ''
                })
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            const saved = await response.json();
            tab.title = saved.name || tab.title;
            renderTabs();
            persistTabs();
            await loadWorkspace();
            switchPane('saved');
            setStatus('Query saved.', 'success');
        } catch (error) {
            setStatus(error instanceof Error ? error.message : 'Could not save the query.', 'error');
        }
    }

    async function deleteSavedQuery(id) {
        if (!antiforgeryToken) {
            setStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }
        try {
            const response = await fetch(`/api/workspace/queries/${encodeURIComponent(id)}`, {
                method: 'DELETE',
                credentials: 'same-origin',
                headers: {
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            await loadWorkspace();
            setStatus('Saved query deleted.', 'neutral');
        } catch (error) {
            setStatus(error instanceof Error ? error.message : 'Could not delete the query.', 'error');
        }
    }

    function openWorkspaceEntry(entry, title) {
        const sql = entry.sql || entry.sqlPreview || '';
        if (!sql) {
            return;
        }
        addTab(sql, title, entry.parametersJson || '');
    }

    function stopStreams() {
        if (eventSource) {
            eventSource.close();
            eventSource = null;
        }
        if (pollTimer) {
            clearTimeout(pollTimer);
            pollTimer = null;
        }
    }

    function statusTone(status) {
        switch (status) {
            case 'Succeeded': return 'success';
            case 'Failed': return 'error';
            case 'Cancelled': return 'warning';
            case 'Running':
            case 'Cancelling': return 'working';
            default: return 'neutral';
        }
    }

    function displayValue(value) {
        if (value === null) {
            return { text: 'NULL', kind: 'null' };
        }
        if (typeof value === 'object') {
            try {
                return { text: JSON.stringify(value), kind: 'json' };
            } catch {
                return { text: '[object]', kind: 'json' };
            }
        }
        return { text: String(value), kind: typeof value };
    }

    function buildGridRow(row, rowIndex, columns) {
        const tr = element('tr', `studio-grid__row studio-grid__row--${rowIndex % 2 === 0 ? 'even' : 'odd'}`);
        tr.setAttribute('aria-rowindex', String(rowIndex + 1));
        tr.appendChild(element('td', 'studio-grid__row-number', rowIndex + 1));
        const values = Array.isArray(row) ? row : [];
        for (let index = 0; index < columns.length; index++) {
            const value = displayValue(values[index]);
            const td = element('td', `studio-grid__value studio-grid__value--${value.kind}`, value.text);
            td.title = value.text;
            tr.appendChild(td);
        }
        return tr;
    }

    function gridSpacer(columnCount, height) {
        const tr = element('tr', 'studio-grid__spacer');
        const td = element('td', '');
        td.colSpan = columnCount;
        td.style.height = `${Math.max(0, height)}px`;
        tr.appendChild(td);
        return tr;
    }

    function renderGridRows(body, rows, columns, scroller) {
        if (rows.length <= virtualThreshold) {
            rows.forEach((row, rowIndex) => body.appendChild(buildGridRow(row, rowIndex, columns)));
            return;
        }

        let frame = 0;
        const draw = () => {
            frame = 0;
            const viewportHeight = scroller.clientHeight || 420;
            const start = Math.max(0, Math.floor(scroller.scrollTop / rowHeight) - 8);
            const visible = Math.ceil(viewportHeight / rowHeight) + 16;
            const end = Math.min(rows.length, start + visible);
            const fragment = document.createDocumentFragment();
            if (start > 0) {
                fragment.appendChild(gridSpacer(columns.length + 1, start * rowHeight));
            }
            for (let index = start; index < end; index++) {
                fragment.appendChild(buildGridRow(rows[index], index, columns));
            }
            if (end < rows.length) {
                fragment.appendChild(gridSpacer(columns.length + 1, (rows.length - end) * rowHeight));
            }
            body.replaceChildren(fragment);
        };
        const schedule = () => {
            if (!frame) {
                frame = requestAnimationFrame(draw);
            }
        };

        scroller.addEventListener('scroll', schedule, { passive: true });
        draw();
        requestAnimationFrame(draw);
    }

    function renderStatement(statement, executionId) {
        const columns = Array.isArray(statement.columns) ? statement.columns : [];
        const rows = Array.isArray(statement.rows) ? statement.rows : [];
        const card = element('article', 'studio-statement');
        const header = element('header', 'studio-statement__header');
        header.appendChild(element('strong', '', `Statement ${statement.index}`));
        header.appendChild(element(
            'span',
            `studio-badge studio-badge--${statusTone(statement.status)}`,
            statement.status));
        if (Number.isFinite(statement.durationMs) && statement.durationMs > 0) {
            header.appendChild(element('span', 'studio-statement__timing', `${statement.durationMs} ms`));
        }
        if (executionId && statement.status === 'Succeeded' && columns.length > 0) {
            const exports = element('span', 'studio-statement__exports');
            exports.appendChild(element('span', 'studio-statement__exports-label', 'Export'));
            [['csv', 'CSV'], ['json', 'JSON']].forEach(([format, label]) => {
                const link = element('a', 'studio-statement__export', label);
                link.href = `/api/exports/${encodeURIComponent(executionId)}/${statement.index}?format=${format}`;
                link.download = '';
                link.dataset.exportFormat = format;
                link.title = 'Download current data by re-running this statement.';
                exports.appendChild(link);
            });
            header.appendChild(exports);
        }
        card.appendChild(header);

        if (statement.sqlPreview) {
            card.appendChild(element('pre', 'studio-statement__sql', statement.sqlPreview));
        }
        if (statement.error) {
            card.appendChild(element('div', 'studio-statement__error', statement.error));
        }

        if (columns.length > 0) {
            const scroller = element('div', 'studio-grid-wrap');
            const table = element('table', 'studio-grid');
            const head = document.createElement('thead');
            const headRow = document.createElement('tr');
            headRow.appendChild(element('th', 'studio-grid__row-number', '#'));
            columns.forEach(column => {
                const th = element('th', '', column.name);
                th.title = column.clrType ? `${column.name} · ${column.clrType}` : column.name;
                if (column.clrType) {
                    th.dataset.type = column.clrType;
                }
                headRow.appendChild(th);
            });
            head.appendChild(headRow);
            table.appendChild(head);

            const body = document.createElement('tbody');
            renderGridRows(body, rows, columns, scroller);
            table.appendChild(body);
            scroller.appendChild(table);
            card.appendChild(scroller);

            if (statement.truncated) {
                card.appendChild(element('p', 'studio-statement__hint', 'Result truncated at the server row limit.'));
            }
        } else if (statement.status === 'Succeeded') {
            card.appendChild(element('p', 'studio-statement__hint', `${statement.affectedRows} row(s) affected.`));
        }

        return card;
    }

    function renderSnapshot(snapshot) {
        const tab = currentTab();
        if (tab) {
            tab.snapshot = snapshot;
        }
        results.replaceChildren();
        const statementCount = Number(snapshot.statementCount) || 0;
        const current = Number(snapshot.currentStatement) || 0;
        const progress = `${current > 0 ? Math.min(current, statementCount) : 0}/${statementCount}`;
        setStatus(`${snapshot.status} · ${progress}`, statusTone(snapshot.status));

        if (snapshot.error) {
            results.appendChild(element('div', 'studio-execution-error', snapshot.error));
        }

        const statements = Array.isArray(snapshot.statements) ? snapshot.statements : [];
        statements.forEach(statement => results.appendChild(renderStatement(statement, snapshot.id)));
        if (statements.length === 0) {
            results.appendChild(element('div', 'studio-empty', 'No statements were returned.'));
        }
    }

    function finish(snapshot) {
        finished = true;
        stopStreams();
        setRunning(false);
        setStatus(`${snapshot.status} · ${snapshot.statementCount} statement(s)`, statusTone(snapshot.status));
        captureActiveTab();
        persistTabs();
        setTimeout(loadWorkspace, 350);
        setTimeout(loadCatalog, 350);
    }

    async function handleSnapshot(snapshot) {
        renderSnapshot(snapshot);
        if (terminalStatuses.has(snapshot.status)) {
            finish(snapshot);
        }
    }

    function pollExecution(executionId) {
        const poll = async () => {
            if (finished || currentExecutionId !== executionId) {
                return;
            }
            try {
                const response = await fetch(`/api/executions/${executionId}`, {
                    credentials: 'same-origin',
                    cache: 'no-store',
                    headers: { Accept: 'application/json' }
                });
                if (!response.ok) {
                    throw new Error(`Execution status failed (${response.status}).`);
                }
                await handleSnapshot(await response.json());
                if (!finished) {
                    pollTimer = setTimeout(poll, 500);
                }
            } catch (error) {
                finished = true;
                setRunning(false);
                setStatus(error instanceof Error ? error.message : 'Execution status failed.', 'error');
            }
        };
        pollTimer = setTimeout(poll, 500);
    }

    function subscribe(executionId) {
        if (typeof EventSource !== 'function') {
            pollExecution(executionId);
            return;
        }

        eventSource = new EventSource(`/api/executions/${executionId}/events`);
        eventSource.addEventListener('snapshot', event => {
            try {
                void handleSnapshot(JSON.parse(event.data));
            } catch {
                setStatus('Received an invalid execution event.', 'error');
            }
        });
        eventSource.onerror = () => {
            if (!finished) {
                if (eventSource) {
                    eventSource.close();
                    eventSource = null;
                }
                pollExecution(executionId);
            }
        };
    }

    async function readError(response, fallback) {
        try {
            const payload = await response.json();
            if (payload && typeof payload.error === 'string') {
                return payload.error;
            }
        } catch {
            // Fall back to the HTTP status.
        }
        return `${fallback || 'Execution request failed'} (${response.status}).`;
    }

    function postExecution(sql, confirmDestructive) {
        return fetch('/api/executions', {
            method: 'POST',
            credentials: 'same-origin',
            headers: {
                'Content-Type': 'application/json',
                Accept: 'application/json',
                RequestVerificationToken: antiforgeryToken
            },
            body: JSON.stringify({
                sql,
                parametersJson: parametersInput ? parametersInput.value : '',
                confirmDestructive
            })
        });
    }

    async function handleExecutionError(response, confirmDestructive) {
        let payload = null;
        const responseText = await response.text();
        try {
            payload = responseText ? JSON.parse(responseText) : null;
        } catch {
            // Fall through to the generic status message.
        }

        if (!confirmDestructive && response.status === 409 && Array.isArray(payload?.safeMode) && payload.safeMode.length > 0) {
            const details = payload.safeMode
                .map(item => `${item.statementIndex}. ${item.reason}`)
                .join('\n');
            const proceed = window.confirm(
                `Safe Mode blocked ${payload.safeMode.length} destructive statement(s):\n\n${details}\n\nRun anyway?`);
            if (proceed) {
                finished = true;
                setRunning(false);
                await run(true);
                return;
            }

            throw new Error('Execution cancelled. Safe Mode blocked destructive SQL.');
        }

        throw new Error(payload?.error || `Execution request failed (${response.status}).`);
    }

    async function run(confirmDestructive = false) {
        const sql = (editor.value || '').trim();
        if (!sql) {
            setStatus('Enter SQL before running.', 'error');
            editor.focus();
            return;
        }
        if (!antiforgeryToken) {
            setStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }

        captureActiveTab();
        persistTabs();
        stopStreams();
        finished = false;
        currentExecutionId = null;
        setRunning(true);
        setStatus('Starting execution…', 'working');

        try {
            const response = await postExecution(sql, confirmDestructive);
            if (!response.ok) {
                await handleExecutionError(response, confirmDestructive);
                return;
            }

            const snapshot = await response.json();
            currentExecutionId = snapshot.id;
            renderSnapshot(snapshot);
            if (terminalStatuses.has(snapshot.status)) {
                finish(snapshot);
            } else {
                subscribe(snapshot.id);
            }
        } catch (error) {
            finished = true;
            setRunning(false);
            setStatus(error instanceof Error ? error.message : 'Execution failed.', 'error');
        }
    }

    async function cancel() {
        if (!currentExecutionId || !antiforgeryToken) {
            return;
        }
        cancelButton.disabled = true;
        setStatus('Requesting cancellation…', 'working');
        try {
            const response = await fetch(`/api/executions/${currentExecutionId}`, {
                method: 'DELETE',
                credentials: 'same-origin',
                headers: {
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            await handleSnapshot(await response.json());
        } catch (error) {
            cancelButton.disabled = false;
            setStatus(error instanceof Error ? error.message : 'Cancellation failed.', 'error');
        }
    }

    function setDataStatus(text, tone) {
        if (!dataStatus) {
            return;
        }
        dataStatus.textContent = text;
        dataStatus.dataset.tone = tone || 'neutral';
    }

    function dataTableNames() {
        if (!tableList) {
            return [];
        }
        return Array.from(tableList.querySelectorAll('button[data-studio-table]'))
            .map(button => button.dataset.studioTable || '')
            .filter(Boolean);
    }

    function syncDataTableOptions() {
        if (!dataTableSelect) {
            return;
        }

        const names = dataTableNames();
        const current = dataTableSelect.value || selectedTableName || '';
        dataTableSelect.replaceChildren();
        names.forEach(name => {
            const option = document.createElement('option');
            option.value = name;
            option.textContent = name;
            dataTableSelect.appendChild(option);
        });

        dataTableSelect.disabled = names.length === 0;
        if (names.length === 0) {
            return;
        }

        dataTableSelect.value = names.find(name => name === current) || names[0];
    }

    function renderDataPage(page) {
        if (!dataGrid) {
            return;
        }

        const columns = Array.isArray(page.columns) ? page.columns : [];
        const rows = Array.isArray(page.rows) ? page.rows : [];
        const editing = page.editingSupported === true;
        updateDataBanners(page, rows, editing);
        renderDataNotes(page, editing);

        dataGrid.replaceChildren();
        if (columns.length === 0) {
            renderDataEmpty('No columns', 'The selected table returned no visible columns.');
            return;
        }

        const scroller = element('div', 'studio-grid-wrap');
        const table = element('table', 'studio-grid');
        table.appendChild(buildGridHead(columns, page, editing));

        const body = document.createElement('tbody');
        rows.forEach((values, rowIndex) => {
            body.appendChild(buildDataRow(values, rowIndex, columns, editing));
        });
        table.appendChild(body);
        scroller.appendChild(table);
        dataGrid.appendChild(scroller);

        if (rows.length === 0) {
            renderDataEmpty('No rows', 'The selected table is empty.');
        }
    }

    function updateDataBanners(page, rows, editing) {
        if (dataMode) {
            dataMode.textContent = editing ? 'Staged editing' : 'Read-only';
            dataMode.dataset.tone = editing ? 'editing' : '';
        }
        if (dataCaption) {
            dataCaption.textContent = `${page.table} · sorted by ${page.orderBy} ${page.descending ? 'desc' : 'asc'}`;
        }
        if (dataMeta) {
            const staged = stagedChanges.length > 0 ? ` · ${stagedChanges.length} staged change(s)` : '';
            dataMeta.textContent = `${rows.length} row(s) · ${Number(page.durationMs) || 0} ms`
                + (page.hasMore ? ' · more rows available' : '')
                + staged;
        }
    }

    function renderDataEmpty(title, detail) {
        const empty = element('div', 'studio-empty');
        empty.appendChild(element('strong', '', title));
        empty.appendChild(element('span', '', detail));
        dataGrid.appendChild(empty);
    }

    function buildGridHead(columns, page, editing) {
        const head = document.createElement('thead');
        const headRow = document.createElement('tr');
        headRow.appendChild(element('th', 'studio-grid__row-number', '#'));
        columns.forEach(column => {
            const cell = document.createElement('th');
            const sort = element('button', 'studio-grid__sort', column.name);
            sort.type = 'button';
            sort.dataset.dataSort = column.name;
            sort.title = `${column.name} · ${column.dataType}`;
            if (page.orderBy === column.name) {
                sort.dataset.direction = page.descending ? 'desc' : 'asc';
                cell.setAttribute('aria-sort', page.descending ? 'descending' : 'ascending');
            }
            cell.appendChild(sort);
            headRow.appendChild(cell);
        });
        if (editing) {
            const actions = element('th', 'studio-grid__actions', '');
            actions.title = 'Stage row delete';
            headRow.appendChild(actions);
        }
        head.appendChild(headRow);
        return head;
    }

    function renderDataNotes(page, editing) {
        if (!dataNote) {
            return;
        }
        const notes = [];
        if (page.editingReason) {
            notes.push(page.editingReason);
        } else if (editing) {
            notes.push('Double-click an editable cell to stage a value. Use × to stage a row delete; an empty input writes NULL.');
        }
        if (page.hasMore) {
            notes.push(`Showing the first ${page.limit} rows. Refine the sort or limit to narrow the preview.`);
        }
        dataNote.textContent = notes.join(' ');
        dataNote.hidden = notes.length === 0;
    }

    function buildDataRow(values, rowIndex, columns, editing) {
        const row = document.createElement('tr');
        row.className = `studio-grid__row studio-grid__row--${rowIndex % 2 === 0 ? 'even' : 'odd'}`;
        row.appendChild(element('td', 'studio-grid__row-number', rowIndex + 1));
        const rowChange = findStagedRowChange(rowIndex);
        if (rowChange?.kind === 'delete') {
            row.classList.add('studio-grid__row--deleted');
        }
        columns.forEach((column, columnIndex) => {
            row.appendChild(buildDataCell(values, column, columnIndex, rowIndex, rowChange, editing));
        });
        if (editing) {
            row.appendChild(buildRowActions(rowIndex));
        }
        return row;
    }

    function buildDataCell(values, column, columnIndex, rowIndex, rowChange, editing) {
        const value = Array.isArray(values) ? values[columnIndex] : null;
        const cell = element('td');
        const editable = editing && column.isEditable !== false && column.isIdentity !== true;
        cell.dataset.rowIndex = String(rowIndex);
        cell.dataset.columnIndex = String(columnIndex);
        if (editable) {
            cell.classList.add('studio-grid__cell--editable');
            cell.dataset.editable = 'true';
            cell.title = 'Double-click to edit';
        }
        if (rowChange?.kind === 'update' && Object.hasOwn(rowChange.values, column.name)) {
            cell.classList.add('studio-grid__cell--dirty');
        }
        if (value === null || value === undefined) {
            cell.textContent = 'NULL';
            cell.classList.add('studio-grid__value--null');
        } else {
            cell.textContent = String(value);
            applyCellType(cell, column.dataType);
        }
        return cell;
    }

    function applyCellType(cell, dataType) {
        if (dataType) {
            cell.dataset.type = dataType;
        }
        if (/^(INT|INTEGER|BIGINT|SMALLINT|REAL|DOUBLE|FLOAT|DECIMAL|NUMERIC)/i.test(dataType || '')) {
            cell.classList.add('studio-grid__value--number');
        } else if (/^(BOOL|BOOLEAN)/i.test(dataType || '')) {
            cell.classList.add('studio-grid__value--boolean');
        }
    }

    function buildRowActions(rowIndex) {
        const actions = element('td', 'studio-grid__actions');
        const deleteButton = element('button', 'studio-grid__delete', '×');
        deleteButton.type = 'button';
        deleteButton.dataset.deleteRow = String(rowIndex);
        deleteButton.title = 'Stage delete for this row';
        deleteButton.setAttribute('aria-label', `Stage delete for row ${rowIndex + 1}`);
        actions.appendChild(deleteButton);
        return actions;
    }

    function keyFingerprint(key) {
        return Object.keys(key || {})
            .sort((left, right) => left.localeCompare(right))
            .map(name => `${name}\u0001${key[name] === null ? '\u0000' : key[name]}`)
            .join('\u0002');
    }

    function findStagedRowChange(rowIndex) {
        if (!dataPage || !Array.isArray(dataPage.rowKeys)) {
            return null;
        }
        const key = dataPage.rowKeys[rowIndex];
        if (!key) {
            return null;
        }
        const fingerprint = keyFingerprint(key);
        return stagedChanges.find(change => keyFingerprint(change.key) === fingerprint) || null;
    }

    function updateDataDirtyState() {
        dataDirty = stagedChanges.length > 0;
        if (dataSaveButton) {
            dataSaveButton.disabled = !dataDirty;
        }
        if (dataDiscardButton) {
            dataDiscardButton.disabled = !dataDirty;
        }
    }

    function stageCellEdit(rowIndex, columnIndex, originalValue, nextValue) {
        if (!dataPage || !Array.isArray(dataPage.rows[rowIndex]) || !Array.isArray(dataPage.columns)) {
            return;
        }
        const column = dataPage.columns[columnIndex];
        const key = Array.isArray(dataPage.rowKeys) ? dataPage.rowKeys[rowIndex] : null;
        if (!column || !key) {
            setDataStatus('This row has no stable identity; reload the table.', 'error');
            renderDataPage(dataPage);
            return;
        }
        if (column.isEditable === false || column.isIdentity === true) {
            setDataStatus('Primary-key and row-id values cannot be edited here.', 'warning');
            renderDataPage(dataPage);
            return;
        }

        const original = originalValue === null || originalValue === undefined ? null : String(originalValue);
        const next = nextValue === null || nextValue === undefined ? null : String(nextValue);
        if (original === next) {
            renderDataPage(dataPage);
            return;
        }

        dataPage.rows[rowIndex][columnIndex] = next;
        const fingerprint = keyFingerprint(key);
        let change = stagedChanges.find(item =>
            item.kind === 'update' && keyFingerprint(item.key) === fingerprint);
        if (!change) {
            change = { kind: 'update', key: { ...key }, values: {}, originalValues: {} };
            stagedChanges.push(change);
        }

        if (!Object.hasOwn(change.originalValues, column.name)) {
            change.originalValues[column.name] = original;
        }
        if (original === next) {
            delete change.values[column.name];
            delete change.originalValues[column.name];
        } else {
            change.values[column.name] = next;
        }

        if (Object.keys(change.values).length === 0) {
            stagedChanges = stagedChanges.filter(item => item !== change);
        }

        renderDataPage(dataPage);
        updateDataDirtyState();
        setDataStatus(
            dataDirty ? `${stagedChanges.length} staged change(s)` : 'Preview ready',
            dataDirty ? 'warning' : 'neutral');
    }

    function stageRowDelete(rowIndex) {
        if (!dataPage || !Array.isArray(dataPage.rowKeys)) {
            return;
        }
        const key = dataPage.rowKeys[rowIndex];
        if (!key) {
            setDataStatus('This row has no stable identity; reload the table.', 'error');
            return;
        }

        const fingerprint = keyFingerprint(key);
        stagedChanges = stagedChanges.filter(item => keyFingerprint(item.key) !== fingerprint);
        const originalValues = {};
        dataPage.columns.forEach((column, columnIndex) => {
            if (column.isIdentity === true) {
                return;
            }
            originalValues[column.name] = dataPage.rows[rowIndex]?.[columnIndex] ?? null;
        });
        stagedChanges.push({
            kind: 'delete',
            key: { ...key },
            values: {},
            originalValues
        });
        dataPage.rows.splice(rowIndex, 1);
        if (Array.isArray(dataPage.rowKeys)) {
            dataPage.rowKeys.splice(rowIndex, 1);
        }
        renderDataPage(dataPage);
        updateDataDirtyState();
        setDataStatus(`${stagedChanges.length} staged change(s)`, 'warning');
    }

    function beginCellEdit(cell) {
        if (dataPage?.editingSupported !== true || cell.dataset.editing === 'true') {
            return;
        }
        const rowIndex = Number.parseInt(cell.dataset.rowIndex || '', 10);
        const columnIndex = Number.parseInt(cell.dataset.columnIndex || '', 10);
        if (!Number.isInteger(rowIndex) || !Number.isInteger(columnIndex)) {
            return;
        }

        const original = dataPage.rows[rowIndex]?.[columnIndex] ?? null;
        const input = element('input', 'studio-grid__editor');
        input.type = 'text';
        input.value = original === null ? '' : String(original);
        input.placeholder = 'NULL';
        input.autocomplete = 'off';
        input.spellcheck = false;
        cell.replaceChildren(input);
        cell.dataset.editing = 'true';
        input.focus();
        input.select();

        let finished = false;
        const finish = commit => {
            if (finished) {
                return;
            }
            finished = true;
            if (commit) {
                const next = input.value === '' ? null : input.value;
                stageCellEdit(rowIndex, columnIndex, original, next);
            } else {
                renderDataPage(dataPage);
            }
        };

        input.addEventListener('keydown', event => {
            if (event.key === 'Enter') {
                event.preventDefault();
                finish(true);
            } else if (event.key === 'Escape') {
                event.preventDefault();
                finish(false);
            }
        });
        input.addEventListener('blur', () => finish(true));
    }


    function confirmDiscardStagedChanges() {
        if (!dataDirty) {
            return true;
        }
        return window.confirm(`Discard ${stagedChanges.length} staged change(s)?`);
    }

    function confirmDataNavigation() {
        if (!confirmDiscardStagedChanges()) {
            return false;
        }
        if (dataDirty) {
            stagedChanges = [];
            dataDirty = false;
            updateDataDirtyState();
        }
        return true;
    }

    function discardStagedChanges() {
        if (!confirmDiscardStagedChanges()) {
            return;
        }
        stagedChanges = [];
        dataDirty = false;
        updateDataDirtyState();
        if (dataPage) {
            void loadDataPage(dataPage.table, dataPage.orderBy, dataPage.descending === true);
        } else {
            setDataStatus('Preview ready', 'neutral');
        }
    }

    async function saveStagedChanges() {
        if (!dataPage || stagedChanges.length === 0) {
            return;
        }
        if (!antiforgeryToken) {
            setDataStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }

        const count = stagedChanges.length;
        const proceed = window.confirm(
            `Apply ${count} staged change(s) to ${dataPage.table}? The whole set is committed in one transaction.`);
        if (!proceed) {
            setDataStatus('Save cancelled. Staged changes are still available.', 'warning');
            return;
        }

        if (dataSaveButton) {
            dataSaveButton.disabled = true;
        }
        setDataStatus('Saving changes…', 'working');
        try {
            const response = await fetch(
                `/api/data/table/changes?name=${encodeURIComponent(dataPage.table)}`,
                {
                    method: 'POST',
                    credentials: 'same-origin',
                    headers: {
                        'Content-Type': 'application/json',
                        Accept: 'application/json',
                        RequestVerificationToken: antiforgeryToken
                    },
                    body: JSON.stringify({
                        changes: stagedChanges,
                        confirmDestructive: true
                    })
                });
            if (!response.ok) {
                throw new Error(await readError(response, 'Saving changes failed'));
            }

            const result = await response.json();
            const table = dataPage.table;
            const orderBy = dataPage.orderBy;
            const descending = dataPage.descending === true;
            stagedChanges = [];
            dataDirty = false;
            updateDataDirtyState();
            await loadDataPage(table, orderBy, descending);
            const applied = Number(result.affectedRows) || count;
            setDataStatus(`Saved ${applied} change(s) in ${Number(result.durationMs) || 0} ms.`, 'success');
        } catch (error) {
            updateDataDirtyState();
            setDataStatus(error instanceof Error ? error.message : 'Saving changes failed.', 'error');
        }
    }


    function applyDataPage(page) {
        dataPage = page;
        selectedTableName = page.table;
        if (dataTableSelect) {
            dataTableSelect.value = page.table;
        }
        renderDataPage(page);
        setDataStatus('Preview ready', 'neutral');
    }

    function renderDataError(error) {
        dataPage = null;
        if (dataCaption) {
            dataCaption.textContent = 'Data preview';
        }
        if (dataMeta) {
            dataMeta.textContent = '';
        }
        if (dataNote) {
            dataNote.hidden = true;
            dataNote.textContent = '';
        }
        dataGrid.replaceChildren();
        const empty = element('div', 'studio-empty');
        empty.appendChild(element('strong', '', 'Preview failed'));
        empty.appendChild(element('span', '', error instanceof Error ? error.message : 'Could not load table data.'));
        dataGrid.appendChild(empty);
        setDataStatus(error instanceof Error ? error.message : 'Preview failed.', 'error');
    }

    async function loadDataPage(tableName, orderBy, descending) {
        if (!dataGrid || !tableName) {
            return;
        }

        const requestId = ++dataRequestId;
        const limit = Number.parseInt(dataLimitSelect?.value || '100', 10) || 100;
        const params = new URLSearchParams({ name: tableName, limit: String(limit) });
        if (orderBy) {
            params.set('orderBy', orderBy);
            params.set('descending', descending === true ? 'true' : 'false');
        }

        setDataStatus('Loading…', 'working');
        if (dataCaption) {
            dataCaption.textContent = `Loading ${tableName}…`;
        }

        try {
            const response = await fetch(`/api/data/table?${params.toString()}`, {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                throw new Error(await readError(response, 'Data preview failed'));
            }

            const page = await response.json();
            if (requestId !== dataRequestId) {
                return;
            }

            applyDataPage(page);
        } catch (error) {
            if (requestId !== dataRequestId) {
                return;
            }

            renderDataError(error);
        }
    }

    function setStudioMode(mode) {
        const next = mode === 'data' ? 'data' : 'query';
        studioMode = next;
        if (workspaceElement) {
            workspaceElement.hidden = next === 'data';
        }
        if (dataWorkspace) {
            dataWorkspace.hidden = next !== 'data';
        }
        modeButtons.forEach(button => {
            const active = button.dataset.studioModeTarget === next;
            button.classList.toggle('studio-rail__item--active', active);
            if (active) {
                button.setAttribute('aria-current', 'page');
            } else {
                button.removeAttribute('aria-current');
            }
        });

        if (next === 'data') {
            syncDataTableOptions();
            const table = selectedTableName || dataTableSelect?.value || dataTableNames()[0] || '';
            if (!table) {
                setDataStatus('No tables available.', 'error');
                return;
            }
            selectedTableName = table;
            if (dataTableSelect) {
                dataTableSelect.value = table;
            }
            void loadDataPage(table, null, false);
        } else {
            editor.focus();
        }
    }

    modeButtons.forEach(button => {
        button.addEventListener('click', () => setStudioMode(button.dataset.studioModeTarget));
    });

    dataGrid?.addEventListener('click', event => {
        const deleteButton = event.target.closest('button[data-delete-row]');
        if (deleteButton && dataPage?.editingSupported === true) {
            stageRowDelete(Number.parseInt(deleteButton.dataset.deleteRow || '', 10));
            return;
        }

        const button = event.target.closest('button[data-data-sort]');
        if (!button || !dataPage) {
            return;
        }
        if (!confirmDataNavigation()) {
            return;
        }
        const column = button.dataset.dataSort || '';
        const descending = dataPage.orderBy === column ? !dataPage.descending : false;
        void loadDataPage(dataPage.table, column, descending);
    });

    dataGrid?.addEventListener('dblclick', event => {
        const cell = event.target.closest('td[data-editable="true"]');
        if (cell) {
            beginCellEdit(cell);
        }
    });

    dataSaveButton?.addEventListener('click', saveStagedChanges);
    dataDiscardButton?.addEventListener('click', discardStagedChanges);

    dataRefreshButton?.addEventListener('click', () => {
        const table = dataPage?.table || dataTableSelect?.value || selectedTableName;
        if (table && confirmDataNavigation()) {
            void loadDataPage(table, dataPage?.orderBy, dataPage?.descending === true);
        }
    });

    dataTableSelect?.addEventListener('change', () => {
        if (!confirmDataNavigation()) {
            if (dataPage && dataTableSelect) {
                dataTableSelect.value = dataPage.table;
            }
            return;
        }
        selectedTableName = dataTableSelect.value;
        void loadDataPage(selectedTableName, null, false);
    });

    dataLimitSelect?.addEventListener('change', () => {
        const table = dataPage?.table || dataTableSelect?.value || selectedTableName;
        if (table && confirmDataNavigation()) {
            void loadDataPage(table, dataPage?.orderBy, dataPage?.descending === true);
        }
    });

    runButton.addEventListener('click', () => run());
    cancelButton.addEventListener('click', cancel);
    transactionBegin?.addEventListener('click', () => transactionAction('POST', '/api/transactions', 'Transaction started.'));
    transactionCommit?.addEventListener('click', () => transactionAction('POST', '/api/transactions/commit', 'Transaction committed.'));
    transactionRollback?.addEventListener('click', () => transactionAction('DELETE', '/api/transactions', 'Transaction rolled back.'));

    initializeTabs();
    initializePalette();
    void loadWorkspace();
    void loadCatalog();
    void loadConnections();
    void loadTransaction();

    connectionSelect?.addEventListener('change', () => activateConnection(connectionSelect.value));
    connectionClose?.addEventListener('click', closeActiveConnection);
    safeModeToggle?.addEventListener('click', toggleSafeMode);

    newTabButton?.addEventListener('click', () => addTab('', null, ''));
    queryTabs?.addEventListener('click', event => {
        const close = event.target.closest('button[data-close-tab]');
        if (close) {
            event.stopPropagation();
            closeTab(close.dataset.closeTab);
            return;
        }
        const tab = event.target.closest('[data-tab-id]');
        if (tab) {
            selectTab(tab.dataset.tabId);
        }
    });
    queryTabs?.addEventListener('dblclick', event => {
        const tab = event.target.closest('[data-tab-id]');
        if (tab && !event.target.closest('button[data-close-tab]')) {
            renameTab(tab.dataset.tabId);
        }
    });
    queryTabs?.addEventListener('keydown', event => {
        const tab = event.target.closest('[data-tab-id]');
        if (tab && (event.key === 'Enter' || event.key === ' ')) {
            event.preventDefault();
            selectTab(tab.dataset.tabId);
        }
    });
    editor.addEventListener('input', schedulePersist);
    parametersInput?.addEventListener('input', schedulePersist);

    sidebarTabs.forEach(button => {
        button.addEventListener('click', () => switchPane(button.dataset.studioPaneTarget));
    });

    saveQueryButton?.addEventListener('click', saveCurrentQuery);
    refreshWorkspaceButton?.addEventListener('click', loadWorkspace);

    savedList?.addEventListener('click', event => {
        const remove = event.target.closest('button[data-delete-saved-id]');
        if (remove) {
            void deleteSavedQuery(remove.dataset.deleteSavedId);
            return;
        }
        const load = event.target.closest('button[data-saved-id]');
        if (!load) {
            return;
        }
        const saved = workspaceState.savedQueries.find(item => item.id === load.dataset.savedId);
        if (saved) {
            openWorkspaceEntry(saved, saved.name);
        }
    });

    historyList?.addEventListener('click', event => {
        const load = event.target.closest('button[data-history-id]');
        if (!load) {
            return;
        }
        const entry = workspaceState.history.find(item => item.id === load.dataset.historyId);
        if (entry) {
            openWorkspaceEntry(entry, 'History');
        }
    });

    window.addEventListener('beforeunload', event => {
        captureActiveTab();
        persistTabs();
        if (dataDirty) {
            event.preventDefault();
        }
    });

    function isPaletteShortcut(event, modifier, key) {
        return event.key === 'F1'
            || (modifier && event.shiftKey && key === 'p')
            || (modifier && !event.shiftKey && key === 'k')
            || (modifier && !event.shiftKey && key === 'o');
    }

    function isRunShortcut(event) {
        const inEditor = document.activeElement === editor
            || document.activeElement === parametersInput;
        return inEditor && (event.key === 'F5' || (event.ctrlKey && event.key === 'Enter'));
    }

    document.addEventListener('keydown', event => {
        if (paletteDialog?.open) {
            return;
        }

        const modifier = event.ctrlKey || event.metaKey;
        const key = event.key.toLowerCase();
        if (isPaletteShortcut(event, modifier, key)) {
            event.preventDefault();
            openPalette();
            return;
        }
        if (modifier && key === 't') {
            event.preventDefault();
            addTab('', null, '');
            return;
        }
        if (modifier && key === 's') {
            event.preventDefault();
            void saveCurrentQuery();
            return;
        }
        if (modifier && event.key === 'PageDown') {
            event.preventDefault();
            selectTabByOffset(1);
            return;
        }
        if (modifier && event.key === 'PageUp') {
            event.preventDefault();
            selectTabByOffset(-1);
            return;
        }

        if (isRunShortcut(event)) {
            event.preventDefault();
            void run();
        }
    });

    if (tableList) {
        tableList.addEventListener('click', event => {
            const button = event.target.closest('button[data-studio-table]');
            if (!button) {
                return;
            }
            const tableName = button.dataset.studioTable || '';
            if (studioMode === 'data') {
                if (!confirmDataNavigation()) {
                    return;
                }
                selectedTableName = tableName;
                syncDataTableOptions();
                if (dataTableSelect) {
                    dataTableSelect.value = tableName;
                }
                void loadDataPage(tableName, null, false);
                return;
            }
            void inspectTable(tableName);
        });
        tableList.addEventListener('dblclick', event => {
            const button = event.target.closest('button[data-studio-table]');
            if (button && studioMode !== 'data') {
                previewTable(button.dataset.studioTable || '', 100);
            }
        });
    }

    inspectorClose?.addEventListener('click', () => {
        if (inspector) {
            inspector.hidden = true;
        }
        selectedTableName = null;
        selectTableButton('');
    });

    if (objectFilter && tableList) {
        objectFilter.addEventListener('input', () => {
            const query = objectFilter.value.trim().toLowerCase();
            tableList.querySelectorAll('li').forEach(item => {
                item.hidden = query.length > 0 && !item.textContent.toLowerCase().includes(query);
            });
        });
    }

    if (themeToggle) {
        const themes = ['dark', 'light', 'system'];
        const applyTheme = theme => {
            document.documentElement.dataset.theme = theme;
            localStorage.setItem('scdb-theme', theme);
            themeToggle.textContent = `Theme: ${theme[0].toUpperCase()}${theme.slice(1)}`;
        };
        const initialTheme = localStorage.getItem('scdb-theme') || 'dark';
        applyTheme(initialTheme);
        themeToggle.addEventListener('click', () => {
            const current = localStorage.getItem('scdb-theme') || 'dark';
            const next = themes[(themes.indexOf(current) + 1) % themes.length];
            applyTheme(next);
        });
    }

    // ── Database accounts and the master password (SharpCoreDB 2.3.9) ────────
    const accountsDialog = document.getElementById('studio-accounts-dialog');
    const accountsSummary = document.getElementById('studio-accounts-summary');
    const accountsUsers = document.getElementById('studio-accounts-users');
    const accountsNote = document.getElementById('studio-accounts-note');
    const accountsNoteText = document.getElementById('studio-accounts-note-text');
    const accountsStatus = document.getElementById('studio-accounts-status');
    const accountUserInput = document.getElementById('studio-account-user');
    const accountCurrentInput = document.getElementById('studio-account-current');
    const accountNextInput = document.getElementById('studio-account-next');
    const masterCurrentInput = document.getElementById('studio-master-current');
    const masterNextInput = document.getElementById('studio-master-next');

    function setAccountsStatus(message, kind) {
        if (!accountsStatus) {
            return;
        }
        accountsStatus.textContent = message || '';
        accountsStatus.dataset.kind = kind || '';
    }

    async function accountsError(response) {
        try {
            const body = await response.json();
            if (body && typeof body.error === 'string' && body.error.length > 0) {
                return body.error;
            }
        } catch {
            // A non-JSON error body is fine: fall back to the status code below.
        }
        return `Request failed (${response.status}).`;
    }

    function renderAccounts(accounts) {
        if (accountsSummary) {
            const count = Array.isArray(accounts.users) ? accounts.users.length : 0;
            accountsSummary.textContent = `${accounts.database} · ${accounts.storageMode} · ${count} user(s)`;
        }
        if (accountsNote && accountsNoteText) {
            accountsNote.hidden = !accounts.unavailableReason;
            accountsNoteText.textContent = accounts.unavailableReason || '';
        }
        if (!accountsUsers) {
            return;
        }
        accountsUsers.replaceChildren();
        const users = Array.isArray(accounts.users) ? accounts.users : [];
        if (users.length === 0) {
            const empty = document.createElement('li');
            empty.className = 'studio-accounts-list__item';
            empty.textContent = 'No database users.';
            accountsUsers.appendChild(empty);
            return;
        }
        users.forEach(name => {
            const item = document.createElement('li');
            item.className = 'studio-accounts-list__item';
            const label = document.createElement('span');
            label.textContent = name;
            const use = document.createElement('button');
            use.type = 'button';
            use.className = 'studio-button';
            use.textContent = 'Use';
            use.title = `Fill the password form with ${name}`;
            use.addEventListener('click', () => {
                if (accountUserInput) {
                    accountUserInput.value = name;
                    accountCurrentInput?.focus();
                }
            });
            const remove = document.createElement('button');
            remove.type = 'button';
            remove.className = 'studio-button studio-button--danger';
            remove.textContent = 'Remove';
            remove.addEventListener('click', () => { void deleteAccount(name); });
            item.append(label, use, remove);
            accountsUsers.appendChild(item);
        });
    }

    async function refreshAccounts() {
        setAccountsStatus('Loading accounts…', '');
        try {
            const response = await fetch('/api/database/accounts', { headers: { Accept: 'application/json' } });
            if (!response.ok) {
                setAccountsStatus(await accountsError(response), 'error');
                return;
            }
            renderAccounts(await response.json());
            setAccountsStatus('', '');
        } catch (error) {
            setAccountsStatus(`Could not load the accounts: ${error.message}`, 'error');
        }
    }

    async function deleteAccount(name) {
        if (!antiforgeryToken) {
            setAccountsStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }
        if (!window.confirm(`Remove the database user "${name}"?`)) {
            return;
        }
        try {
            const response = await fetch(`/api/database/users/${encodeURIComponent(name)}`, {
                method: 'DELETE',
                headers: { RequestVerificationToken: antiforgeryToken }
            });
            if (!response.ok) {
                setAccountsStatus(await accountsError(response), 'error');
                return;
            }
            setAccountsStatus(`Removed "${name}".`, 'ok');
            await refreshAccounts();
        } catch (error) {
            setAccountsStatus(`Could not remove the user: ${error.message}`, 'error');
        }
    }

    async function postAccountAction(path, payload, successMessage) {
        if (!antiforgeryToken) {
            setAccountsStatus('Missing antiforgery token. Reload the page.', 'error');
            return null;
        }
        try {
            const response = await fetch(path, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify(payload)
            });
            if (!response.ok) {
                setAccountsStatus(await accountsError(response), 'error');
                return null;
            }
            setAccountsStatus(successMessage, 'ok');
            return response.status === 204 ? {} : await response.json();
        } catch (error) {
            setAccountsStatus(`Request failed: ${error.message}`, 'error');
            return null;
        }
    }

    async function changeAccountPassword() {
        const user = accountUserInput?.value.trim() || '';
        if (!user) {
            setAccountsStatus('Enter the user whose password changes.', 'error');
            return;
        }
        const result = await postAccountAction(
            `/api/database/users/${encodeURIComponent(user)}/password`,
            { currentPassword: accountCurrentInput?.value || '', newPassword: accountNextInput?.value || '' },
            `Password changed for "${user}".`);
        if (result && accountCurrentInput && accountNextInput) {
            accountCurrentInput.value = '';
            accountNextInput.value = '';
        }
    }

    async function changeMasterPassword() {
        const result = await postAccountAction(
            '/api/database/password',
            { currentPassword: masterCurrentInput?.value || '', newPassword: masterNextInput?.value || '' },
            'Master password changed. Reconnect with the new password.');
        if (!result) {
            return;
        }
        // The endpoint closed this session on purpose (SCDMS only ever held the old password), so the only
        // honest next step is a reconnect.
        window.setTimeout(() => window.location.assign('/studio'), 1500);
    }

    document.getElementById('studio-accounts-open')?.addEventListener('click', () => {
        if (typeof accountsDialog?.showModal === 'function') {
            accountsDialog.showModal();
        }
        void refreshAccounts();
    });
    document.getElementById('studio-accounts-close')?.addEventListener('click', () => accountsDialog?.close());
    document.getElementById('studio-accounts-cancel')?.addEventListener('click', () => accountsDialog?.close());
    document.getElementById('studio-account-apply')?.addEventListener('click', () => { void changeAccountPassword(); });
    document.getElementById('studio-master-apply')?.addEventListener('click', () => { void changeMasterPassword(); });

    // ── Storage-layout conversion (SharpCoreDB 2.3.9 logical copy) ───────────
    const convertDialog = document.getElementById('studio-convert-dialog');
    const convertTargetInput = document.getElementById('studio-convert-target');
    const convertPasswordInput = document.getElementById('studio-convert-password');
    const convertStatus = document.getElementById('studio-convert-status');

    function setConvertStatus(message, kind) {
        if (!convertStatus) {
            return;
        }
        convertStatus.textContent = message || '';
        convertStatus.dataset.kind = kind || '';
    }

    async function convertStorage() {
        if (!antiforgeryToken) {
            setConvertStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }
        const targetPath = convertTargetInput?.value.trim() || '';
        const targetPassword = convertPasswordInput?.value || '';
        if (!targetPath || !targetPassword) {
            setConvertStatus('Enter a target path and the master password for the new database.', 'error');
            return;
        }

        setConvertStatus('Converting… the copy runs through the engine and can take a while for a large database.', '');
        try {
            const response = await fetch('/api/database/convert', {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify({ targetPath, targetPassword })
            });
            if (!response.ok) {
                let message = `Request failed (${response.status}).`;
                try {
                    const body = await response.json();
                    if (body && typeof body.error === 'string' && body.error.length > 0) {
                        message = body.error;
                    }
                } catch {
                    // A non-JSON error body is fine: the status line above already says what happened.
                }
                setConvertStatus(message, 'error');
                return;
            }

            const outcome = await response.json();
            setConvertStatus(
                `Converted ${outcome.tablesCopied} table(s) and ${outcome.rowsCopied} row(s) into ${outcome.target}. `
                + 'Connect to that path with the new password to use the copy.',
                'ok');
            if (convertPasswordInput) {
                convertPasswordInput.value = '';
            }
        } catch (error) {
            setConvertStatus(`Could not convert the database: ${error.message}`, 'error');
        }
    }

    document.getElementById('studio-convert-open')?.addEventListener('click', () => {
        if (typeof convertDialog?.showModal === 'function') {
            convertDialog.showModal();
        }
    });
    document.getElementById('studio-convert-close')?.addEventListener('click', () => convertDialog?.close());
    document.getElementById('studio-convert-cancel')?.addEventListener('click', () => convertDialog?.close());
    document.getElementById('studio-convert-apply')?.addEventListener('click', () => { void convertStorage(); });
})();





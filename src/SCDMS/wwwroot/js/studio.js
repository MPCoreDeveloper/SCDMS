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
    const dataAddRowButton = document.getElementById('studio-data-add-row');
    const dataSaveButton = document.getElementById('studio-data-save');
    const dataDiscardButton = document.getElementById('studio-data-discard');
    const dataPrevButton = document.getElementById('studio-data-prev');
    const dataNextButton = document.getElementById('studio-data-next');
    const dataPageLabel = document.getElementById('studio-data-page');
    const dataFilterColumn = document.getElementById('studio-data-filter-column');
    const dataFilterOperator = document.getElementById('studio-data-filter-operator');
    const dataFilterValue = document.getElementById('studio-data-filter-value');
    const dataFilterAdd = document.getElementById('studio-data-filter-add');
    const dataFilterClear = document.getElementById('studio-data-filter-clear');
    const dataFilterList = document.getElementById('studio-data-filters');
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
    let stagedInserts = [];
    let nextInsertId = 1;
    let dataFilters = [];
    let dataOffset = 0;
    let dataDirty = false;
    const maxDataFilters = 10;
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
            option.title = `${connection.displayTarget}\n${offered}/${features.length} capabilities offered${connection.localReadOnly ? '\nRead-only' : ''}${connection.safeModeEnabled ? '\nSafe Mode on' : '\nSafe Mode off'}${connection.localSqlDialect ? `\nSQL dialect: ${connection.localSqlDialect}` : ''}${connection.localSqliteRowIdMode ? `\nSQLite rowid: ${connection.localSqliteRowIdMode}` : ''}${connection.localConcurrencyMode ? `\nConcurrency: ${connection.localConcurrencyMode}` : ''}`;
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
            { label: 'Show Backups', hint: '', action: () => document.getElementById('studio-backups-open')?.click() },
            { label: 'New Table Designer', hint: 'Schema', action: () => document.getElementById('studio-designer-open')?.click() },
            { label: 'Export SQL Script', hint: 'SQL File', action: () => document.getElementById('studio-sqlfile-open')?.click() },
            { label: 'Import SQL Script', hint: 'SQL File', action: () => document.getElementById('studio-sqlfile-open')?.click() },
            { label: 'Show Database Accounts', hint: '', action: () => document.getElementById('studio-accounts-open')?.click() },
            { label: 'Convert Storage Layout', hint: 'Local', action: () => document.getElementById('studio-convert-open')?.click() },
            { label: 'Open Classic UI', hint: '', action: () => { window.location.href = '/classic'; } }
        ];

        if (!finished) {
            commands.unshift({ label: 'Cancel Execution', hint: '', action: () => cancel() });
        }
        if (themeToggle) {
            commands.push({ label: 'Cycle Theme', hint: '', action: () => themeToggle.click() });
        }
        catalogObjects.forEach(objectInfo => {
            const kindLabel = objectInfo.kind === 'view' ? 'View'
                : objectInfo.kind === 'procedure' ? 'Procedure'
                : objectInfo.kind === 'sequence' ? 'Sequence' : 'Table';
            commands.push({
                label: `Open ${kindLabel}: ${objectInfo.name}`,
                hint: kindLabel,
                action: () => (objectInfo.kind === 'procedure'
                    ? inspectProcedure(objectInfo.name)
                    : objectInfo.kind === 'sequence'
                        ? inspectSequence(objectInfo.name)
                        : inspectTable(objectInfo.name))
            });

            if (objectInfo.kind !== 'procedure' && objectInfo.kind !== 'sequence') {
                // A procedure or sequence has no rows: only tables and views get a data command.
                commands.push({
                    label: `Browse Data: ${objectInfo.name}`,
                    hint: 'Read-only',
                    action: () => {
                        selectedTableName = objectInfo.name;
                        setStudioMode('data');
                    }
                });
            }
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

    /** Draws the 14px object icon: a table grid, a view eyelid or three code lines for a procedure. */
    function createTreeIcon(kind) {
        const svgNs = 'http://www.w3.org/2000/svg';
        const icon = document.createElementNS(svgNs, 'svg');
        icon.setAttribute('viewBox', '0 0 14 14');
        icon.setAttribute('aria-hidden', 'true');

        if (kind === 'view') {
            const outline = document.createElementNS(svgNs, 'path');
            outline.setAttribute('d', 'M1 7s2.4-4 6-4 6 4 6 4-2.4 4-6 4-6-4-6-4Z');
            const pupil = document.createElementNS(svgNs, 'path');
            pupil.setAttribute('d', 'M4.5 7a1.5 1.5 0 1 0 3 0 1.5 1.5 0 1 0-3 0');
            icon.append(outline, pupil);
            return icon;
        }

        if (kind === 'procedure') {
            // A stored procedure is a script, not a grid: three code lines read differently at a glance.
            const lines = document.createElementNS(svgNs, 'path');
            lines.setAttribute('d', 'M2 3.5h10M2 7h6.5M2 10.5h10');
            icon.appendChild(lines);
            return icon;
        }

        if (kind === 'sequence') {
            // A sequence is a running counter: a rising step, not a grid.
            const step = document.createElementNS(svgNs, 'path');
            step.setAttribute('d', 'M1.5 11h2.5V8h2.5V5h2.5V2h2.5');
            icon.appendChild(step);
            return icon;
        }

        const grid = document.createElementNS(svgNs, 'rect');
        grid.setAttribute('x', '1');
        grid.setAttribute('y', '2');
        grid.setAttribute('width', '12');
        grid.setAttribute('height', '10');
        grid.setAttribute('rx', '1');
        const split = document.createElementNS(svgNs, 'path');
        split.setAttribute('d', 'M1 5h12M4 2v10');
        icon.append(grid, split);
        return icon;
    }

    function renderCatalogTree() {
        if (!tableList) {
            return;
        }

        tableList.replaceChildren();
        catalogObjects.forEach(objectInfo => {
            const kind = objectInfo.kind || 'table';
            const item = element('li', '');
            const button = element('button', '');
            button.type = 'button';
            button.dataset.studioTable = objectInfo.name;
            button.dataset.studioKind = kind;
            button.title = kind === 'view'
                ? `${objectInfo.name} (view)`
                : kind === 'procedure' ? `${objectInfo.name} (stored procedure)`
                    : kind === 'sequence' ? `${objectInfo.name} (sequence)` : objectInfo.name;

            button.appendChild(createTreeIcon(kind));
            button.appendChild(element('span', 'studio-truncate', objectInfo.name));
            if (kind !== 'table') {
                button.appendChild(element('span', 'studio-tree__kind', kind));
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
            `schema ${details.schema || 'public'} · ${isView ? 'view' : 'table'} · ${details.columns?.length ?? 0} columns · ${details.indexes?.length ?? 0} indexes · ${details.triggers?.length ?? 0} triggers · ${keySummary}`));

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
            if (column.isIdentity) flags.push(column.identityGeneration || 'IDENTITY');
            if (column.isGenerated) flags.push('GEN');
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
        const generatedColumns = columns.filter(column => column.isGenerated);
        if (generatedColumns.length > 0) {
            const summary = generatedColumns
                .map(column => `${column.name} AS (${column.generationExpression ?? '…'})`
                    + (column.generatedStorage ? ` ${column.generatedStorage}` : ''))
                .join(', ');
            inspectorBody.appendChild(element('div', 'studio-inspector__meta', `Generated columns: ${summary}`));
        }
        const identityColumns = columns.filter(column => column.isIdentity);
        if (identityColumns.length > 0) {
            const summary = identityColumns
                .map(column => `${column.name} ${column.identityGeneration || 'BY DEFAULT'}`
                    + ` (START WITH ${column.identityStart ?? 1} INCREMENT BY ${column.identityIncrement ?? 1})`)
                .join(', ');
            inspectorBody.appendChild(element('div', 'studio-inspector__meta', `Identity columns: ${summary}`));
        }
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

    /** Shows a stored procedure: declared parameters plus the CREATE PROCEDURE script (SharpCoreDB 2.3.11). */
    async function inspectProcedure(procedureName) {
        if (!inspector || !inspectorBody) {
            return;
        }
        selectedTableName = procedureName;
        selectTableButton(procedureName);
        inspector.hidden = false;
        inspectorBody.replaceChildren(element('div', 'studio-inspector__meta', 'Loading procedure…'));
        try {
            const response = await fetch(`/api/catalog/procedure?name=${encodeURIComponent(procedureName)}`, {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            renderProcedureInspector(await response.json());
        } catch (error) {
            inspectorBody.replaceChildren(element(
                'div',
                'studio-inspector__warning',
                error instanceof Error ? error.message : 'Could not load the procedure.'));
        }
    }

    function renderProcedureInspector(details) {
        if (!inspector || !inspectorBody) {
            return;
        }
        inspector.hidden = false;
        inspectorBody.replaceChildren();

        const title = element('h3', 'studio-inspector__title', details.name);
        title.appendChild(element('span', 'studio-tree__kind', 'procedure'));
        inspectorBody.appendChild(title);

        const parameters = Array.isArray(details.parameters) ? details.parameters : [];
        inspectorBody.appendChild(element(
            'div',
            'studio-inspector__meta',
            `procedure · ${parameters.length} parameter(s)`));

        const actions = element('div', 'studio-inspector__actions');
        actions.appendChild(addInspectorAction(
            'Open script',
            'studio-button--primary',
            () => openTableDdl(details.name, details.ddl)));
        inspectorBody.appendChild(actions);

        appendProcedureParameters(inspectorBody, parameters);
        if (details.ddlIsApproximate) {
            inspectorBody.appendChild(element(
                'div',
                'studio-inspector__warning',
                'The script is approximate: the active metadata route returned no complete definition.'));
        }
        inspectorBody.appendChild(element('pre', 'studio-inspector__ddl', details.ddl || 'No DDL available.'));
    }

    /** Shows a sequence: start, increment, last handed-out value and its CREATE SEQUENCE (SharpCoreDB 2.3.17). */
    async function inspectSequence(sequenceName) {
        if (!inspector || !inspectorBody) {
            return;
        }
        selectedTableName = sequenceName;
        selectTableButton(sequenceName);
        inspector.hidden = false;
        inspectorBody.replaceChildren(element('div', 'studio-inspector__meta', 'Loading sequence…'));
        try {
            const response = await fetch(`/api/catalog/sequence?name=${encodeURIComponent(sequenceName)}`, {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                throw new Error(await readError(response));
            }
            renderSequenceInspector(await response.json());
        } catch (error) {
            inspectorBody.replaceChildren(element(
                'div',
                'studio-inspector__warning',
                error instanceof Error ? error.message : 'Could not load the sequence.'));
        }
    }

    function renderSequenceInspector(details) {
        if (!inspector || !inspectorBody) {
            return;
        }
        inspector.hidden = false;
        inspectorBody.replaceChildren();

        const title = element('h3', 'studio-inspector__title', details.name);
        title.appendChild(element('span', 'studio-tree__kind', 'sequence'));
        inspectorBody.appendChild(title);

        const currentValue = details.currentValue === null || details.currentValue === undefined
            ? 'not used yet'
            : String(details.currentValue);
        inspectorBody.appendChild(element(
            'div',
            'studio-inspector__meta',
            `schema ${details.schema || 'public'} · START WITH ${details.startWith ?? 1}`
            + ` · INCREMENT BY ${details.incrementBy ?? 1} · last value ${currentValue}`));

        const actions = element('div', 'studio-inspector__actions');
        actions.appendChild(addInspectorAction(
            'Open script',
            'studio-button--primary',
            () => openTableDdl(details.name, details.ddl)));
        inspectorBody.appendChild(actions);

        if (details.ddlIsApproximate) {
            inspectorBody.appendChild(element(
                'div',
                'studio-inspector__warning',
                'The script is approximate: the active metadata route returned no complete definition.'));
        }
        inspectorBody.appendChild(element('pre', 'studio-inspector__ddl', details.ddl || 'No DDL available.'));
    }

    /** Renders the declared parameters (name, type, IN/OUT/INOUT) of a procedure. */
    function appendProcedureParameters(inspectorBody, parameters) {
        if (parameters.length === 0) {
            inspectorBody.appendChild(element('div', 'studio-inspector__meta', 'This procedure takes no parameters.'));
            return;
        }
        const table = element('table', 'studio-inspector__columns');
        const head = document.createElement('thead');
        const headRow = document.createElement('tr');
        ['Parameter', 'Type', 'Mode'].forEach(label => headRow.appendChild(element('th', '', label)));
        head.appendChild(headRow);
        table.appendChild(head);
        const body = document.createElement('tbody');
        parameters.forEach(parameter => {
            const row = document.createElement('tr');
            row.appendChild(element('td', '', parameter.name));
            row.appendChild(element('td', '', parameter.typeName));
            row.appendChild(element('td', '', parameter.mode));
            body.appendChild(row);
        });
        table.appendChild(body);
        inspectorBody.appendChild(table);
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
        // A stored procedure has no columns, key or row locator, so the Data activity must not offer it.
        const procedureNames = new Set(
            catalogObjects
                .filter(objectInfo => objectInfo.kind === 'procedure')
                .map(objectInfo => objectInfo.name));
        return Array.from(tableList.querySelectorAll('button[data-studio-table]'))
            .map(button => button.dataset.studioTable || '')
            .filter(name => name && !procedureNames.has(name));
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

        // A procedure (or an object that vanished) is not a data target: drop the selection so the
        // activity falls back to a real table instead of requesting a preview that cannot exist.
        if (selectedTableName && !names.includes(selectedTableName)) {
            selectedTableName = null;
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
        syncDataFilterColumns(columns);
        renderDataFilters();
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
        if (editing) {
            stagedInserts.forEach(draft => {
                body.appendChild(buildInsertRow(draft, columns));
            });
        }
        table.appendChild(body);
        scroller.appendChild(table);
        dataGrid.appendChild(scroller);

        if (rows.length === 0 && stagedInserts.length === 0) {
            renderDataEmpty('No rows', 'The selected table returned no rows for this view.');
        }
    }

    function updateDataBanners(page, rows, editing) {
        if (dataMode) {
            dataMode.textContent = editing ? 'Staged editing' : 'Read-only';
            dataMode.dataset.tone = editing ? 'editing' : '';
        }
        if (dataCaption) {
            const filterCount = dataFilters.length > 0 ? ` · ${dataFilters.length} filter(s)` : '';
            dataCaption.textContent =
                `${page.table} · sorted by ${page.orderBy} ${page.descending ? 'desc' : 'asc'}${filterCount}`;
        }
        if (dataMeta) {
            const offset = Number(page.offset) || 0;
            const range = rows.length > 0 ? `rows ${offset + 1}–${offset + rows.length}` : 'no rows';
            const stagedCount = stagedChanges.length + stagedInserts.length;
            const staged = stagedCount > 0 ? ` · ${stagedCount} staged change(s)` : '';
            dataMeta.textContent = `${range} · ${Number(page.durationMs) || 0} ms`
                + (page.hasMore ? ' · more rows available' : '')
                + staged;
        }
        updateDataPager(page, rows);
    }

    function updateDataPager(page, rows) {
        const offset = Number(page.offset) || 0;
        if (dataPageLabel) {
            dataPageLabel.textContent = rows.length > 0 ? `Rows ${offset + 1}–${offset + rows.length}` : 'No rows';
        }
        if (dataPrevButton) {
            dataPrevButton.disabled = offset <= 0;
        }
        if (dataNextButton) {
            dataNextButton.disabled = page.hasMore !== true;
        }
        if (dataAddRowButton) {
            dataAddRowButton.disabled = page.editingSupported !== true;
        }
    }

    function syncDataFilterColumns(columns) {
        if (!dataFilterColumn) {
            return;
        }
        const current = dataFilterColumn.value;
        dataFilterColumn.replaceChildren();
        columns.forEach(column => {
            const option = document.createElement('option');
            option.value = column.name;
            option.textContent = column.name;
            dataFilterColumn.appendChild(option);
        });
        dataFilterColumn.disabled = columns.length === 0;
        if (columns.some(column => column.name === current)) {
            dataFilterColumn.value = current;
        }
        if (dataFilterAdd) {
            dataFilterAdd.disabled = columns.length === 0;
        }
    }

    function filterDisplayText(filter) {
        const labels = {
            eq: '=', ne: '≠', lt: '<', lte: '≤', gt: '>', gte: '≥',
            contains: 'contains', startsWith: 'starts with', endsWith: 'ends with',
            isNull: 'is null', isNotNull: 'is not null'
        };
        const operator = labels[filter.operator] || filter.operator;
        if (filter.operator === 'isNull' || filter.operator === 'isNotNull') {
            return `${filter.column} ${operator}`;
        }
        return `${filter.column} ${operator} “${filter.value}”`;
    }

    function renderDataFilters() {
        if (dataFilterClear) {
            dataFilterClear.hidden = dataFilters.length === 0;
        }
        if (!dataFilterList) {
            return;
        }
        dataFilterList.replaceChildren();
        dataFilters.forEach((filter, index) => {
            const chip = element('li', 'studio-filter-chip');
            chip.appendChild(element('span', '', filterDisplayText(filter)));
            const remove = element('button', 'studio-filter-chip__remove', '×');
            remove.type = 'button';
            remove.dataset.removeFilter = String(index);
            remove.title = 'Remove filter';
            remove.setAttribute('aria-label', `Remove filter ${filterDisplayText(filter)}`);
            chip.appendChild(remove);
            dataFilterList.appendChild(chip);
        });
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
            notes.push('Double-click an editable cell to stage a value; an empty input writes NULL. Use × to stage a row delete or drop a new row, and Add row to stage an insert.');
        }
        if (page.hasMore) {
            notes.push('Use Next for the following page, or add a filter to narrow the preview.');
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

    function buildInsertRow(draft, columns) {
        const row = document.createElement('tr');
        row.className = 'studio-grid__row studio-grid__row--insert';
        row.dataset.insertId = String(draft.id);
        row.appendChild(element('td', 'studio-grid__row-number', '+'));

        columns.forEach((column, columnIndex) => {
            const cell = element('td');
            cell.dataset.insertId = String(draft.id);
            cell.dataset.columnIndex = String(columnIndex);
            // SharpCoreDB 2.3.17 refuses an INSERT that names a computed column, so the new-row
            // editor leaves generated columns out: the engine derives them.
            if (column.isGenerated !== true) {
                cell.dataset.insertEditable = 'true';
                cell.classList.add('studio-grid__cell--editable');
                cell.title = 'Double-click to set the insert value';
            } else {
                cell.title = 'Generated column: derived by the engine, not part of the INSERT';
            }
            const hasValue = Object.hasOwn(draft.values, column.name);
            const value = hasValue ? draft.values[column.name] : undefined;
            if (!hasValue) {
                cell.textContent = '—';
                cell.classList.add('studio-grid__value--unset');
            } else if (value === null) {
                cell.textContent = 'NULL';
                cell.classList.add('studio-grid__value--null');
            } else {
                cell.textContent = String(value);
                applyCellType(cell, column.dataType);
            }
            if (hasValue) {
                cell.classList.add('studio-grid__cell--dirty');
            }
            row.appendChild(cell);
        });

        const actions = element('td', 'studio-grid__actions');
        const removeButton = element('button', 'studio-grid__delete', '×');
        removeButton.type = 'button';
        removeButton.dataset.removeInsert = String(draft.id);
        removeButton.title = 'Remove this new row';
        removeButton.setAttribute('aria-label', 'Remove this new row');
        actions.appendChild(removeButton);
        row.appendChild(actions);
        return row;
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

    function stagedChangeCount() {
        return stagedChanges.length + stagedInserts.length;
    }

    function updateDataDirtyState() {
        dataDirty = stagedChangeCount() > 0;
        if (dataSaveButton) {
            dataSaveButton.disabled = !dataDirty;
        }
        if (dataDiscardButton) {
            dataDiscardButton.disabled = !dataDirty;
        }
    }

    function stageInsertEdit(insertId, columnIndex, nextValue) {
        if (!dataPage || !Array.isArray(dataPage.columns)) {
            return;
        }
        const draft = stagedInserts.find(item => item.id === insertId);
        const column = dataPage.columns[columnIndex];
        if (!draft || !column) {
            return;
        }
        if (column.isGenerated === true) {
            setDataStatus('Generated columns are derived by the engine and cannot be set here.', 'warning');
            renderDataPage(dataPage);
            return;
        }
        draft.values[column.name] = nextValue;
        renderDataPage(dataPage);
        updateDataDirtyState();
        setDataStatus(`${stagedChangeCount()} staged change(s)`, 'warning');
    }

    function addInsertRow() {
        if (!dataPage || dataPage.editingSupported !== true) {
            return;
        }
        stagedInserts.push({ id: nextInsertId, values: {} });
        nextInsertId += 1;
        renderDataPage(dataPage);
        updateDataDirtyState();
        setDataStatus('New row staged. Double-click a cell to set its value; untouched cells are left out of the INSERT.', 'warning');
    }

    function removeInsertRow(insertId) {
        stagedInserts = stagedInserts.filter(item => item.id !== insertId);
        if (dataPage) {
            renderDataPage(dataPage);
        }
        updateDataDirtyState();
        setDataStatus(
            stagedChangeCount() > 0 ? `${stagedChangeCount()} staged change(s)` : 'Preview ready',
            stagedChangeCount() > 0 ? 'warning' : 'neutral');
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
            dataDirty ? `${stagedChangeCount()} staged change(s)` : 'Preview ready',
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
        setDataStatus(`${stagedChangeCount()} staged change(s)`, 'warning');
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


    function beginInsertCellEdit(cell) {
        if (dataPage?.editingSupported !== true || cell.dataset.editing === 'true') {
            return;
        }
        const insertId = Number.parseInt(cell.dataset.insertId || '', 10);
        const columnIndex = Number.parseInt(cell.dataset.columnIndex || '', 10);
        const draft = stagedInserts.find(item => item.id === insertId);
        const column = Array.isArray(dataPage.columns) ? dataPage.columns[columnIndex] : null;
        if (!draft || !column) {
            return;
        }

        const hasValue = Object.hasOwn(draft.values, column.name);
        const current = hasValue ? draft.values[column.name] : null;
        const input = element('input', 'studio-grid__editor');
        input.type = 'text';
        input.value = current === null || current === undefined ? '' : String(current);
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
                stageInsertEdit(insertId, columnIndex, next);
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
        return window.confirm(`Discard ${stagedChangeCount()} staged change(s)?`);
    }

    function confirmDataNavigation() {
        if (!confirmDiscardStagedChanges()) {
            return false;
        }
        if (dataDirty) {
            stagedChanges = [];
            stagedInserts = [];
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
        stagedInserts = [];
        dataDirty = false;
        updateDataDirtyState();
        if (dataPage) {
            void loadDataPage(dataPage.table, dataPage.orderBy, dataPage.descending === true);
        } else {
            setDataStatus('Preview ready', 'neutral');
        }
    }

    async function saveStagedChanges() {
        if (!dataPage || stagedChangeCount() === 0) {
            return;
        }
        if (!antiforgeryToken) {
            setDataStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }
        if (stagedInserts.some(draft => Object.keys(draft.values).length === 0)) {
            setDataStatus('Set at least one value for every new row, or remove it before saving.', 'error');
            return;
        }

        const count = stagedChangeCount();
        const changes = [
            ...stagedChanges,
            ...stagedInserts.map(draft => ({ kind: 'insert', values: draft.values }))
        ];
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
                        changes,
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
            stagedInserts = [];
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
        dataOffset = Number(page.offset) || 0;
        dataFilters = Array.isArray(page.filters)
            ? page.filters.map(filter => ({
                column: filter.column,
                operator: filter.operator,
                value: filter.value === undefined ? null : filter.value
            }))
            : [];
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
        if (dataPrevButton) {
            dataPrevButton.disabled = true;
        }
        if (dataNextButton) {
            dataNextButton.disabled = true;
        }
        if (dataAddRowButton) {
            dataAddRowButton.disabled = true;
        }
        if (dataPageLabel) {
            dataPageLabel.textContent = 'No rows';
        }
        renderDataFilters();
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
        if (dataOffset > 0) {
            params.set('offset', String(dataOffset));
        }
        if (dataFilters.length > 0) {
            params.set('filters', JSON.stringify(dataFilters));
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

    function reloadDataView() {
        const table = dataPage?.table || dataTableSelect?.value || selectedTableName;
        if (table) {
            void loadDataPage(table, dataPage?.orderBy, dataPage?.descending === true);
        }
    }

    function goToDataPage(delta) {
        if (!dataPage) {
            return;
        }
        const pageSize = Number(dataPage.limit) || 100;
        const currentOffset = Number(dataPage.offset) || 0;
        const nextOffset = Math.max(0, currentOffset + (delta * pageSize));
        if (nextOffset === currentOffset) {
            return;
        }
        if (!confirmDataNavigation()) {
            return;
        }
        dataOffset = nextOffset;
        reloadDataView();
    }

    function addDataFilter() {
        if (!dataPage || !dataFilterColumn || !dataFilterOperator) {
            return;
        }
        const column = dataFilterColumn.value;
        const operator = dataFilterOperator.value;
        if (!column || !operator) {
            return;
        }
        if (dataFilters.length >= maxDataFilters) {
            setDataStatus(`At most ${maxDataFilters} filters are allowed.`, 'warning');
            return;
        }
        const isNullOperator = operator === 'isNull' || operator === 'isNotNull';
        const value = isNullOperator ? null : (dataFilterValue?.value ?? '');
        if (!confirmDataNavigation()) {
            return;
        }
        dataFilters.push({ column, operator, value });
        dataOffset = 0;
        if (dataFilterValue) {
            dataFilterValue.value = '';
        }
        reloadDataView();
    }

    function removeDataFilter(index) {
        if (!Number.isInteger(index) || index < 0 || index >= dataFilters.length) {
            return;
        }
        if (!confirmDataNavigation()) {
            return;
        }
        dataFilters.splice(index, 1);
        dataOffset = 0;
        renderDataFilters();
        reloadDataView();
    }

    function clearDataFilters() {
        if (dataFilters.length === 0) {
            return;
        }
        if (!confirmDataNavigation()) {
            return;
        }
        dataFilters = [];
        dataOffset = 0;
        renderDataFilters();
        reloadDataView();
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
            if (!dataPage || dataPage.table !== table) {
                dataFilters = [];
                dataOffset = 0;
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
        const removeInsertButton = event.target.closest('button[data-remove-insert]');
        if (removeInsertButton) {
            removeInsertRow(Number.parseInt(removeInsertButton.dataset.removeInsert || '', 10));
            return;
        }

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
        dataOffset = 0;
        void loadDataPage(dataPage.table, column, descending);
    });

    dataGrid?.addEventListener('dblclick', event => {
        const insertCell = event.target.closest('td[data-insert-editable="true"]');
        if (insertCell) {
            beginInsertCellEdit(insertCell);
            return;
        }
        const cell = event.target.closest('td[data-editable="true"]');
        if (cell) {
            beginCellEdit(cell);
        }
    });

    dataAddRowButton?.addEventListener('click', addInsertRow);
    dataSaveButton?.addEventListener('click', saveStagedChanges);
    dataDiscardButton?.addEventListener('click', discardStagedChanges);
    dataPrevButton?.addEventListener('click', () => goToDataPage(-1));
    dataNextButton?.addEventListener('click', () => goToDataPage(1));
    dataFilterAdd?.addEventListener('click', addDataFilter);
    dataFilterClear?.addEventListener('click', clearDataFilters);
    dataFilterValue?.addEventListener('keydown', event => {
        if (event.key === 'Enter') {
            event.preventDefault();
            addDataFilter();
        }
    });
    dataFilterOperator?.addEventListener('change', () => {
        const isNullOperator = dataFilterOperator.value === 'isNull' || dataFilterOperator.value === 'isNotNull';
        if (dataFilterValue) {
            dataFilterValue.disabled = isNullOperator;
            if (isNullOperator) {
                dataFilterValue.value = '';
            }
        }
    });
    dataFilterList?.addEventListener('click', event => {
        const removeButton = event.target.closest('button[data-remove-filter]');
        if (removeButton) {
            removeDataFilter(Number.parseInt(removeButton.dataset.removeFilter || '', 10));
        }
    });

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
        dataFilters = [];
        dataOffset = 0;
        void loadDataPage(selectedTableName, null, false);
    });

    dataLimitSelect?.addEventListener('change', () => {
        const table = dataPage?.table || dataTableSelect?.value || selectedTableName;
        if (table && confirmDataNavigation()) {
            dataOffset = 0;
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
            const kind = button.dataset.studioKind || 'table';
            if (studioMode === 'data') {
                if (kind === 'procedure' || kind === 'sequence') {
                    // A stored procedure or sequence has no rows to page or edit; keep the inspector as the target.
                    if (kind === 'sequence') {
                        void inspectSequence(tableName);
                    } else {
                        void inspectProcedure(tableName);
                    }
                    return;
                }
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
            if (kind === 'procedure') {
                void inspectProcedure(tableName);
                return;
            }
            if (kind === 'sequence') {
                void inspectSequence(tableName);
                return;
            }
            void inspectTable(tableName);
        });
        tableList.addEventListener('dblclick', event => {
            const button = event.target.closest('button[data-studio-table]');
            if (!button || studioMode === 'data') {
                return;
            }
            const tableName = button.dataset.studioTable || '';
            const doubleClickKind = button.dataset.studioKind || 'table';
            if (doubleClickKind === 'procedure' || doubleClickKind === 'sequence') {
                // A SELECT against a procedure or sequence would just fail, so open its script instead.
                if (doubleClickKind === 'sequence') {
                    void inspectSequence(tableName);
                } else {
                    void inspectProcedure(tableName);
                }
                return;
            }
            previewTable(tableName, 100);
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

    // ── Backups (SharpCoreDB 2.3.11: embedded CreateBackup + typed server backup RPCs) ──
    const backupsDialog = document.getElementById('studio-backups-dialog');
    const backupsSummary = document.getElementById('studio-backups-summary');
    const backupsList = document.getElementById('studio-backups-list');
    const backupsNote = document.getElementById('studio-backups-note');
    const backupsNoteText = document.getElementById('studio-backups-note-text');
    const backupsStatus = document.getElementById('studio-backups-status');
    const backupTargetInput = document.getElementById('studio-backup-target');
    const backupPasswordInput = document.getElementById('studio-backup-password');
    const backupModeSelect = document.getElementById('studio-backup-mode');
    const backupKindSelect = document.getElementById('studio-backup-kind');
    const backupBaseInput = document.getElementById('studio-backup-base');
    const backupCreateButton = document.getElementById('studio-backup-create');
    let backupSource = 'local';
    let backupCanRestore = false;

    function setBackupsStatus(message, kind) {
        if (!backupsStatus) {
            return;
        }
        backupsStatus.textContent = message || '';
        backupsStatus.dataset.kind = kind || '';
    }

    function formatBytes(bytes) {
        if (!Number.isFinite(bytes) || bytes <= 0) {
            return 'empty';
        }
        const units = ['B', 'KB', 'MB', 'GB', 'TB'];
        let value = bytes;
        let unit = 0;
        while (value >= 1024 && unit < units.length - 1) {
            value /= 1024;
            unit += 1;
        }
        return `${value.toFixed(value >= 10 || unit === 0 ? 0 : 1)} ${units[unit]}`;
    }

    function describeBackup(backup) {
        const parts = [];
        if (backup.kind) {
            parts.push(backup.kind);
        }
        parts.push(formatBytes(backup.sizeBytes));
        if (backup.createdUtc) {
            parts.push(formatWhen(backup.createdUtc));
        }
        if (backup.baseId) {
            parts.push(`base ${backup.baseId}`);
        }
        return parts.join(' · ');
    }

    function backupItem(backup) {
        const item = document.createElement('li');
        item.className = 'studio-accounts-list__item';
        const label = document.createElement('span');
        label.className = 'studio-truncate scdb-mono';
        label.textContent = backup.id;
        label.title = backup.path || backup.id;
        item.appendChild(label);

        const meta = document.createElement('span');
        meta.className = 'scdb-text-muted scdb-text-12';
        meta.textContent = describeBackup(backup);
        item.appendChild(meta);

        if (backupSource === 'server' && backupCanRestore) {
            const restore = document.createElement('button');
            restore.type = 'button';
            restore.className = 'studio-button studio-button--danger';
            restore.textContent = 'Restore';
            restore.title = `Restore ${backup.id}: replaces the live database after the server validates it`;
            restore.addEventListener('click', () => { void restoreBackup(backup.id); });
            item.appendChild(restore);
        }

        return item;
    }

    function renderBackups(list) {
        backupSource = list.source === 'server' ? 'server' : 'local';
        backupCanRestore = list.canRestore === true;

        if (backupsSummary) {
            const count = Array.isArray(list.backups) ? list.backups.length : 0;
            const where = list.directory ? ` · ${list.directory}` : '';
            backupsSummary.textContent = `${list.database} · ${backupSource} · ${count} backup(s)${where}`;
        }
        if (backupsNote && backupsNoteText) {
            backupsNote.hidden = !list.unavailableReason;
            backupsNoteText.textContent = list.unavailableReason || '';
        }
        document.querySelectorAll('[data-backup-scope]').forEach(group => {
            group.hidden = group.dataset.backupScope !== backupSource;
        });
        if (backupCreateButton) {
            backupCreateButton.disabled = list.canCreate !== true;
        }

        if (!backupsList) {
            return;
        }
        backupsList.replaceChildren();
        const backups = Array.isArray(list.backups) ? list.backups : [];
        if (backups.length === 0) {
            const empty = document.createElement('li');
            empty.className = 'studio-accounts-list__item';
            empty.textContent = backupSource === 'server'
                ? 'The server reports no backups for this database.'
                : 'No backups yet: create one and it lands in the folder above.';
            backupsList.appendChild(empty);
            return;
        }
        backups.forEach(backup => backupsList.appendChild(backupItem(backup)));
    }

    /**
     * Loads and renders the backups. <paramref name="announce"/> is false when the caller already set a
     * message (a created or restored backup), so a refresh never erases the outcome it reports.
     */
    async function loadBackups(announce) {
        if (announce) {
            setBackupsStatus('Loading backups…', '');
        }
        try {
            const response = await fetch('/api/database/backups', {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!response.ok) {
                setBackupsStatus(await readError(response, `Request failed (${response.status}).`), 'error');
                return;
            }
            renderBackups(await response.json());
            if (announce) {
                setBackupsStatus('', '');
            }
        } catch (error) {
            setBackupsStatus(`Could not load the backups: ${error.message}`, 'error');
        }
    }

    async function refreshBackups() {
        await loadBackups(true);
    }

    function buildBackupRequest() {
        if (backupSource === 'server') {
            return {
                kind: backupKindSelect?.value || 'full',
                baseId: backupBaseInput?.value.trim() || null
            };
        }
        return {
            // An empty path means "the SCDMS Backups folder"; an empty password reuses the connection's.
            targetPath: backupTargetInput?.value.trim() || null,
            targetPassword: backupPasswordInput?.value || null,
            mode: backupModeSelect?.value || 'logicalCopy'
        };
    }

    async function createBackup() {
        if (!antiforgeryToken) {
            setBackupsStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }
        setBackupsStatus(
            backupSource === 'server'
                ? 'Asking the server to take a backup…'
                : 'Copying the database through the engine… this can take a while for a large database.',
            '');
        try {
            const response = await fetch('/api/database/backups', {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify(buildBackupRequest())
            });
            if (!response.ok) {
                setBackupsStatus(await readError(response, `Request failed (${response.status}).`), 'error');
                return;
            }
            const outcome = await response.json();
            const detail = outcome.backup?.path || outcome.backup?.id || 'the new backup';
            setBackupsStatus(
                backupSource === 'server'
                    ? `Created backup ${detail}.`
                    : `Created ${detail} (${outcome.tablesCopied} table(s), ${outcome.rowsCopied} row(s)).`,
                'ok');
            if (backupPasswordInput) {
                backupPasswordInput.value = '';
            }
            // Refresh the list without clearing the message that reports this backup.
            await loadBackups(false);
        } catch (error) {
            setBackupsStatus(`Could not create the backup: ${error.message}`, 'error');
        }
    }

    async function restoreBackup(backupId) {
        if (!antiforgeryToken) {
            setBackupsStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }
        const confirmed = window.confirm(
            `Restore backup "${backupId}"? This replaces the live database's files. `
            + 'The server validates the restored database and rolls the restore back if validation fails.');
        if (!confirmed) {
            return;
        }
        setBackupsStatus(`Restoring ${backupId}…`, '');
        try {
            const response = await fetch(`/api/database/backups/${encodeURIComponent(backupId)}/restore`, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify({ confirmDestructive: true })
            });
            if (!response.ok) {
                setBackupsStatus(await readError(response, `Request failed (${response.status}).`), 'error');
                await loadBackups(false);
                return;
            }
            const outcome = await response.json();
            setBackupsStatus(
                `Restored ${outcome.backupId}: ${formatBytes(outcome.bytesRestored)} written`
                + `${outcome.validated ? ', validated' : ''}${outcome.rolledBack ? ', rolled back' : ''}.`,
                'ok');
            await loadBackups(false);
        } catch (error) {
            setBackupsStatus(`Could not restore the backup: ${error.message}`, 'error');
        }
    }

    backupCreateButton?.addEventListener('click', () => { void createBackup(); });
    document.getElementById('studio-backups-refresh')?.addEventListener('click', () => { void refreshBackups(); });
    document.getElementById('studio-backups-close')?.addEventListener('click', () => backupsDialog?.close());
    document.getElementById('studio-backups-cancel')?.addEventListener('click', () => backupsDialog?.close());
    document.getElementById('studio-backups-open')?.addEventListener('click', () => {
        if (typeof backupsDialog?.showModal === 'function') {
            backupsDialog.showModal();
        }
        void refreshBackups();
    });

    // ── Table designer (create table + indexes; live DDL preview) ───────────
    const designerDialog = document.getElementById('studio-designer-dialog');
    const designerTableInput = document.getElementById('studio-designer-table');
    const designerColumnsHost = document.getElementById('studio-designer-columns');
    const designerForeignKeysHost = document.getElementById('studio-designer-fks');
    const designerIndexesHost = document.getElementById('studio-designer-indexes');
    const designerSql = document.getElementById('studio-designer-sql');
    const designerErrors = document.getElementById('studio-designer-errors');
    const designerStatus = document.getElementById('studio-designer-status');
    const designerCreateButton = document.getElementById('studio-designer-create');
    const designerOpenQueryButton = document.getElementById('studio-designer-open-query');
    const designerDataTypes = [
        'INTEGER', 'BIGINT', 'TEXT', 'REAL', 'DECIMAL', 'BOOLEAN', 'BLOB',
        'DATETIME', 'GUID', 'ULID', 'ROWREF', 'VECTOR'
    ];
    const designerFkActions = ['NO ACTION', 'CASCADE', 'SET NULL', 'RESTRICT'];
    let designerColumns = [];
    let designerForeignKeys = [];
    let designerIndexes = [];
    let designerPreviewTimer = null;
    let designerPreviewSeq = 0;
    let designerPreviewSql = '';

    function setDesignerStatus(message, tone) {
        if (!designerStatus) {
            return;
        }
        designerStatus.textContent = message || '';
        designerStatus.dataset.tone = tone || 'neutral';
    }

    function createDesignerColumn(name, dataType, options) {
        const settings = options || {};
        return {
            name: name || '',
            dataType: dataType || 'TEXT',
            isPrimaryKey: settings.isPrimaryKey === true,
            isAutoIncrement: settings.isAutoIncrement === true,
            isNullable: settings.isNullable !== false,
            isUnique: settings.isUnique === true,
            defaultValue: settings.defaultValue || '',
            check: settings.check || '',
            generatedExpression: settings.generatedExpression || '',
            generatedStorage: settings.generatedStorage === 'STORED' ? 'STORED' : 'VIRTUAL',
            identityGeneration: settings.identityGeneration || '',
            identityStart: settings.identityStart ?? '',
            identityIncrement: settings.identityIncrement ?? ''
        };
    }

    function seedDesigner() {
        designerColumns = [
            createDesignerColumn('id', 'INTEGER', { isPrimaryKey: true, isAutoIncrement: true, isNullable: false }),
            createDesignerColumn('name', 'TEXT', { isNullable: false })
        ];
        designerForeignKeys = [];
        designerIndexes = [];
    }

    function designerFlag(label, title, checked, onChange, ariaLabel) {
        const wrapper = element('label', 'studio-designer-flag');
        wrapper.title = title;
        const input = document.createElement('input');
        input.type = 'checkbox';
        input.checked = checked === true;
        input.setAttribute('aria-label', ariaLabel || title);
        input.addEventListener('change', () => onChange(input.checked));
        wrapper.appendChild(input);
        wrapper.appendChild(document.createTextNode(label));
        return wrapper;
    }

    function buildDesignerRequest() {
        return {
            tableName: designerTableInput?.value ?? '',
            columns: designerColumns.map(column => ({
                name: column.name,
                dataType: column.dataType,
                isNullable: column.isNullable,
                isAutoIncrement: column.isAutoIncrement,
                isUnique: column.isUnique,
                default: column.defaultValue.trim() === '' ? null : column.defaultValue,
                check: column.check.trim() === '' ? null : column.check,
                generatedExpression: column.generatedExpression.trim() === '' ? null : column.generatedExpression,
                generatedStorage: column.generatedExpression.trim() === '' ? null : column.generatedStorage,
                identityGeneration: column.identityGeneration.trim() === '' ? null : column.identityGeneration,
                identityStart: column.identityStart === '' || column.identityStart === null || column.identityStart === undefined
                    ? null
                    : Number(column.identityStart),
                identityIncrement: column.identityIncrement === '' || column.identityIncrement === null || column.identityIncrement === undefined
                    ? null
                    : Number(column.identityIncrement)
            })),
            primaryKeyColumns: designerColumns
                .filter(column => column.isPrimaryKey)
                .map(column => column.name),
            foreignKeys: designerForeignKeys.map(foreignKey => ({
                column: foreignKey.column,
                referencedTable: foreignKey.referencedTable,
                referencedColumn: foreignKey.referencedColumn.trim() === '' ? null : foreignKey.referencedColumn,
                onDelete: foreignKey.onDelete,
                onUpdate: 'NO ACTION'
            })),
            indexes: designerIndexes.map(index => ({
                name: index.name,
                columns: index.columnsText.split(',').map(part => part.trim()).filter(part => part.length > 0),
                isUnique: index.isUnique
            }))
        };
    }

    function renderDesignerColumns() {
        if (!designerColumnsHost) {
            return;
        }
        designerColumnsHost.replaceChildren();
        designerColumns.forEach((column, index) => {
            const row = element('div', 'studio-designer-row studio-designer-row--column');

            const nameInput = element('input', 'scdb-input scdb-mono');
            nameInput.type = 'text';
            nameInput.value = column.name;
            nameInput.placeholder = 'column';
            nameInput.autocomplete = 'off';
            nameInput.spellcheck = false;
            nameInput.setAttribute('aria-label', `Column ${index + 1} name`);
            nameInput.addEventListener('input', () => {
                column.name = nameInput.value;
                scheduleDesignerPreview();
            });
            nameInput.addEventListener('change', () => renderDesignerForeignKeys());
            row.appendChild(nameInput);

            const typeSelect = element('select', 'scdb-input');
            typeSelect.setAttribute('aria-label', `Column ${index + 1} type`);
            designerDataTypes.forEach(type => {
                const option = document.createElement('option');
                option.value = type;
                option.textContent = type;
                typeSelect.appendChild(option);
            });
            typeSelect.value = column.dataType;
            typeSelect.addEventListener('change', () => {
                column.dataType = typeSelect.value;
                scheduleDesignerPreview();
            });
            row.appendChild(typeSelect);

            row.appendChild(designerFlag('PK', 'Primary key', column.isPrimaryKey, checked => {
                column.isPrimaryKey = checked;
                scheduleDesignerPreview();
            }, `Column ${index + 1} primary key`));
            row.appendChild(designerFlag('AI', 'Auto-increment (single INTEGER/BIGINT primary key)', column.isAutoIncrement, checked => {
                column.isAutoIncrement = checked;
                scheduleDesignerPreview();
            }, `Column ${index + 1} auto-increment`));
            row.appendChild(designerFlag('Null', 'Nullable', column.isNullable, checked => {
                column.isNullable = checked;
                scheduleDesignerPreview();
            }, `Column ${index + 1} nullable`));
            row.appendChild(designerFlag('UQ', 'Unique constraint', column.isUnique, checked => {
                column.isUnique = checked;
                scheduleDesignerPreview();
            }, `Column ${index + 1} unique`));

            const defaultInput = element('input', 'scdb-input scdb-mono');
            defaultInput.type = 'text';
            defaultInput.value = column.defaultValue;
            defaultInput.placeholder = 'default';
            defaultInput.autocomplete = 'off';
            defaultInput.spellcheck = false;
            defaultInput.setAttribute('aria-label', `Column ${index + 1} default`);
            defaultInput.addEventListener('input', () => {
                column.defaultValue = defaultInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(defaultInput);

            const checkInput = element('input', 'scdb-input scdb-mono');
            checkInput.type = 'text';
            checkInput.value = column.check;
            checkInput.placeholder = 'CHECK (…)';
            checkInput.autocomplete = 'off';
            checkInput.spellcheck = false;
            checkInput.setAttribute('aria-label', `Column ${index + 1} check expression`);
            checkInput.addEventListener('input', () => {
                column.check = checkInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(checkInput);

            const generatedInput = element('input', 'scdb-input scdb-mono');
            generatedInput.type = 'text';
            generatedInput.value = column.generatedExpression;
            generatedInput.placeholder = 'GENERATED AS (…)';
            generatedInput.title = 'GENERATED ALWAYS AS (…) expression; leave empty for a plain column';
            generatedInput.autocomplete = 'off';
            generatedInput.spellcheck = false;
            generatedInput.setAttribute('aria-label', `Column ${index + 1} generated expression`);
            generatedInput.addEventListener('input', () => {
                column.generatedExpression = generatedInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(generatedInput);

            const generatedStorageSelect = element('select', 'scdb-input');
            generatedStorageSelect.title = 'Storage of a generated column';
            generatedStorageSelect.setAttribute('aria-label', `Column ${index + 1} generated storage`);
            ['VIRTUAL', 'STORED'].forEach(storage => {
                const option = document.createElement('option');
                option.value = storage;
                option.textContent = storage;
                generatedStorageSelect.appendChild(option);
            });
            generatedStorageSelect.value = column.generatedStorage;
            generatedStorageSelect.addEventListener('change', () => {
                column.generatedStorage = generatedStorageSelect.value;
                scheduleDesignerPreview();
            });
            row.appendChild(generatedStorageSelect);

            const identitySelect = element('select', 'scdb-input');
            identitySelect.title = 'GENERATED {ALWAYS|BY DEFAULT} AS IDENTITY; only for an AUTOINCREMENT key';
            identitySelect.setAttribute('aria-label', `Column ${index + 1} identity generation`);
            [['', 'not identity'], ['ALWAYS', 'ALWAYS'], ['BY DEFAULT', 'BY DEFAULT']].forEach(([value, label]) => {
                const option = document.createElement('option');
                option.value = value;
                option.textContent = label;
                identitySelect.appendChild(option);
            });
            identitySelect.value = column.identityGeneration;
            identitySelect.addEventListener('change', () => {
                column.identityGeneration = identitySelect.value;
                scheduleDesignerPreview();
            });
            row.appendChild(identitySelect);

            const identityStartInput = element('input', 'scdb-input scdb-mono');
            identityStartInput.type = 'number';
            identityStartInput.value = column.identityStart;
            identityStartInput.placeholder = 'identity start';
            identityStartInput.title = 'START WITH of an identity column (default 1)';
            identityStartInput.setAttribute('aria-label', `Column ${index + 1} identity start`);
            identityStartInput.addEventListener('input', () => {
                column.identityStart = identityStartInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(identityStartInput);

            const identityIncrementInput = element('input', 'scdb-input scdb-mono');
            identityIncrementInput.type = 'number';
            identityIncrementInput.value = column.identityIncrement;
            identityIncrementInput.placeholder = 'identity step';
            identityIncrementInput.title = 'INCREMENT BY of an identity column (default 1, not 0)';
            identityIncrementInput.setAttribute('aria-label', `Column ${index + 1} identity increment`);
            identityIncrementInput.addEventListener('input', () => {
                column.identityIncrement = identityIncrementInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(identityIncrementInput);

            const removeButton = element('button', 'studio-grid__delete', '×');
            removeButton.type = 'button';
            removeButton.title = 'Remove column';
            removeButton.setAttribute('aria-label', `Remove column ${index + 1}`);
            removeButton.addEventListener('click', () => {
                designerColumns.splice(index, 1);
                renderDesigner();
            });
            row.appendChild(removeButton);

            designerColumnsHost.appendChild(row);
        });
    }

    function designerColumnNames() {
        return designerColumns
            .map(column => column.name.trim())
            .filter(name => name.length > 0);
    }

    function renderDesignerForeignKeys() {
        if (!designerForeignKeysHost) {
            return;
        }
        designerForeignKeysHost.replaceChildren();
        const names = designerColumnNames();
        designerForeignKeys.forEach((foreignKey, index) => {
            const row = element('div', 'studio-designer-row studio-designer-row--fk');

            const columnSelect = element('select', 'scdb-input');
            columnSelect.setAttribute('aria-label', `Foreign key ${index + 1} column`);
            const emptyOption = document.createElement('option');
            emptyOption.value = '';
            emptyOption.textContent = 'column…';
            columnSelect.appendChild(emptyOption);
            const options = [...names];
            if (foreignKey.column && !options.some(name => name.toLowerCase() === foreignKey.column.toLowerCase())) {
                options.push(foreignKey.column);
            }
            options.forEach(name => {
                const option = document.createElement('option');
                option.value = name;
                option.textContent = name;
                columnSelect.appendChild(option);
            });
            columnSelect.value = foreignKey.column;
            columnSelect.addEventListener('change', () => {
                foreignKey.column = columnSelect.value;
                scheduleDesignerPreview();
            });
            row.appendChild(columnSelect);

            const tableInput = element('input', 'scdb-input scdb-mono');
            tableInput.type = 'text';
            tableInput.value = foreignKey.referencedTable;
            tableInput.placeholder = 'references table';
            tableInput.autocomplete = 'off';
            tableInput.spellcheck = false;
            tableInput.setAttribute('aria-label', `Foreign key ${index + 1} referenced table`);
            tableInput.addEventListener('input', () => {
                foreignKey.referencedTable = tableInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(tableInput);

            const targetColumnInput = element('input', 'scdb-input scdb-mono');
            targetColumnInput.type = 'text';
            targetColumnInput.value = foreignKey.referencedColumn;
            targetColumnInput.placeholder = 'column (optional)';
            targetColumnInput.autocomplete = 'off';
            targetColumnInput.spellcheck = false;
            targetColumnInput.setAttribute('aria-label', `Foreign key ${index + 1} referenced column`);
            targetColumnInput.addEventListener('input', () => {
                foreignKey.referencedColumn = targetColumnInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(targetColumnInput);

            const actionSelect = element('select', 'scdb-input');
            actionSelect.setAttribute('aria-label', `Foreign key ${index + 1} on delete`);
            designerFkActions.forEach(action => {
                const option = document.createElement('option');
                option.value = action;
                option.textContent = action;
                actionSelect.appendChild(option);
            });
            actionSelect.value = foreignKey.onDelete;
            actionSelect.addEventListener('change', () => {
                foreignKey.onDelete = actionSelect.value;
                scheduleDesignerPreview();
            });
            row.appendChild(actionSelect);

            const removeButton = element('button', 'studio-grid__delete', '×');
            removeButton.type = 'button';
            removeButton.title = 'Remove foreign key';
            removeButton.setAttribute('aria-label', `Remove foreign key ${index + 1}`);
            removeButton.addEventListener('click', () => {
                designerForeignKeys.splice(index, 1);
                renderDesigner();
            });
            row.appendChild(removeButton);

            designerForeignKeysHost.appendChild(row);
        });
    }

    function renderDesignerIndexes() {
        if (!designerIndexesHost) {
            return;
        }
        designerIndexesHost.replaceChildren();
        designerIndexes.forEach((index, rowIndex) => {
            const row = element('div', 'studio-designer-row studio-designer-row--index');

            const nameInput = element('input', 'scdb-input scdb-mono');
            nameInput.type = 'text';
            nameInput.value = index.name;
            nameInput.placeholder = 'index name';
            nameInput.autocomplete = 'off';
            nameInput.spellcheck = false;
            nameInput.setAttribute('aria-label', `Index ${rowIndex + 1} name`);
            nameInput.addEventListener('input', () => {
                index.name = nameInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(nameInput);

            const columnsInput = element('input', 'scdb-input scdb-mono');
            columnsInput.type = 'text';
            columnsInput.value = index.columnsText;
            columnsInput.placeholder = 'columns (comma separated)';
            columnsInput.autocomplete = 'off';
            columnsInput.spellcheck = false;
            columnsInput.setAttribute('aria-label', `Index ${rowIndex + 1} columns`);
            columnsInput.addEventListener('input', () => {
                index.columnsText = columnsInput.value;
                scheduleDesignerPreview();
            });
            row.appendChild(columnsInput);

            row.appendChild(designerFlag('Unique', 'Unique index', index.isUnique, checked => {
                index.isUnique = checked;
                scheduleDesignerPreview();
            }, `Index ${rowIndex + 1} unique`));

            const removeButton = element('button', 'studio-grid__delete', '×');
            removeButton.type = 'button';
            removeButton.title = 'Remove index';
            removeButton.setAttribute('aria-label', `Remove index ${rowIndex + 1}`);
            removeButton.addEventListener('click', () => {
                designerIndexes.splice(rowIndex, 1);
                renderDesigner();
            });
            row.appendChild(removeButton);

            designerIndexesHost.appendChild(row);
        });
    }

    function renderDesigner() {
        renderDesignerColumns();
        renderDesignerForeignKeys();
        renderDesignerIndexes();
        scheduleDesignerPreview(0);
    }

    function renderDesignerErrors(errors) {
        if (!designerErrors) {
            return;
        }
        designerErrors.replaceChildren();
        errors.forEach(message => designerErrors.appendChild(element('li', '', message)));
    }

    function updateDesignerActions(hasSql, isValid) {
        if (designerOpenQueryButton) {
            designerOpenQueryButton.disabled = hasSql !== true;
        }
        if (designerCreateButton) {
            designerCreateButton.disabled = isValid !== true;
        }
    }

    function resetDesignerState() {
        seedDesigner();
        if (designerTableInput) {
            designerTableInput.value = '';
        }
        designerPreviewSql = '';
        if (designerSql) {
            designerSql.textContent = '';
        }
        renderDesignerErrors([]);
        updateDesignerActions(false, false);
        renderDesignerColumns();
        renderDesignerForeignKeys();
        renderDesignerIndexes();
        setDesignerStatus('', '');
    }

    function scheduleDesignerPreview(delay) {
        if (designerPreviewTimer !== null) {
            window.clearTimeout(designerPreviewTimer);
        }
        designerPreviewTimer = window.setTimeout(() => {
            designerPreviewTimer = null;
            void runDesignerPreview();
        }, typeof delay === 'number' ? delay : 250);
    }

    async function runDesignerPreview() {
        if (!designerSql) {
            return;
        }
        const seq = ++designerPreviewSeq;
        const request = buildDesignerRequest();
        try {
            const response = await fetch('/api/schema/table/preview', {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                    'Content-Type': 'application/json',
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify(request)
            });
            if (!response.ok) {
                throw new Error(await readError(response, 'Preview failed'));
            }
            const preview = await response.json();
            if (seq !== designerPreviewSeq) {
                return;
            }
            const errors = Array.isArray(preview.errors) ? preview.errors : [];
            designerPreviewSql = typeof preview.sql === 'string' ? preview.sql : '';
            designerSql.textContent = designerPreviewSql.length > 0
                ? designerPreviewSql
                : 'Add a table name and at least one column to see the generated SQL.';
            renderDesignerErrors(errors);
            updateDesignerActions(designerPreviewSql.length > 0, designerPreviewSql.length > 0 && errors.length === 0);
        } catch (error) {
            if (seq !== designerPreviewSeq) {
                return;
            }
            designerPreviewSql = '';
            designerSql.textContent = '';
            const message = error instanceof Error ? error.message : 'Preview failed.';
            renderDesignerErrors([message]);
            updateDesignerActions(false, false);
        }
    }

    async function createDesignedTable() {
        if (!antiforgeryToken) {
            setDesignerStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }
        if (designerCreateButton) {
            designerCreateButton.disabled = true;
        }
        setDesignerStatus('Creating the table…', 'working');
        try {
            const response = await fetch('/api/schema/table', {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                    'Content-Type': 'application/json',
                    Accept: 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify(buildDesignerRequest())
            });
            if (!response.ok) {
                const message = await readError(response, 'Creating the table failed');
                setDesignerStatus(message, 'error');
                renderDesignerErrors([message]);
                scheduleDesignerPreview(0);
                return;
            }

            const outcome = await response.json();
            designerDialog?.close();
            resetDesignerState();
            if (statusMessage) {
                statusMessage.textContent = `Created table ${outcome.tableName} (${Number(outcome.executedStatements) || 1}`
                    + ` statement(s) in ${Number(outcome.durationMs) || 0} ms).`;
            }
            await loadCatalog();
            void inspectTable(outcome.tableName);
        } catch (error) {
            setDesignerStatus(error instanceof Error ? error.message : 'Creating the table failed.', 'error');
            scheduleDesignerPreview(0);
        }
    }

    document.getElementById('studio-designer-open')?.addEventListener('click', () => {
        if (designerColumns.length === 0) {
            resetDesignerState();
        }
        if (typeof designerDialog?.showModal === 'function') {
            designerDialog.showModal();
        }
        designerTableInput?.focus();
        scheduleDesignerPreview(0);
    });
    document.getElementById('studio-designer-close')?.addEventListener('click', () => designerDialog?.close());
    document.getElementById('studio-designer-cancel')?.addEventListener('click', () => designerDialog?.close());
    document.getElementById('studio-designer-add-column')?.addEventListener('click', () => {
        designerColumns.push(createDesignerColumn('', 'TEXT'));
        renderDesigner();
    });
    document.getElementById('studio-designer-add-fk')?.addEventListener('click', () => {
        designerForeignKeys.push({ column: '', referencedTable: '', referencedColumn: '', onDelete: 'NO ACTION' });
        renderDesigner();
    });
    document.getElementById('studio-designer-add-index')?.addEventListener('click', () => {
        designerIndexes.push({ name: '', columnsText: '', isUnique: false });
        renderDesigner();
    });
    designerTableInput?.addEventListener('input', () => scheduleDesignerPreview());
    designerCreateButton?.addEventListener('click', () => { void createDesignedTable(); });
    designerOpenQueryButton?.addEventListener('click', () => {
        const sql = designerPreviewSql;
        if (!sql) {
            return;
        }
        const title = `Design: ${designerTableInput?.value.trim() || 'table'}`;
        designerDialog?.close();
        setStudioMode('query');
        addTab(sql, title, '');
    });

    // ── SQL file export / import (ANSI, T-SQL, PostgreSQL, MySQL) ──────────────
    const sqlFileDialog = document.getElementById('studio-sqlfile-dialog');
    const sqlExportDialect = document.getElementById('studio-sql-export-dialect');
    const sqlExportSchema = document.getElementById('studio-sql-export-schema');
    const sqlExportData = document.getElementById('studio-sql-export-data');
    const sqlExportStart = document.getElementById('studio-sql-export-start');
    const sqlImportFile = document.getElementById('studio-sql-import-file');
    const sqlImportInfo = document.getElementById('studio-sql-import-info');
    const sqlImportStart = document.getElementById('studio-sql-import-start');
    const sqlFileStatus = document.getElementById('studio-sqlfile-status');
    let sqlImportSelection = null;

    function setSqlFileStatus(message, tone) {
        if (!sqlFileStatus) {
            return;
        }
        sqlFileStatus.textContent = message || '';
        sqlFileStatus.dataset.tone = tone || '';
    }

    function startSqlExport() {
        const includeSchema = Boolean(sqlExportSchema?.checked);
        const includeData = Boolean(sqlExportData?.checked);
        if (!includeSchema && !includeData) {
            setSqlFileStatus('Choose schema, data or both for the export.', 'error');
            return;
        }

        const dialect = sqlExportDialect?.value || 'ansi';
        const url = `/api/exports/sql?dialect=${encodeURIComponent(dialect)}`
            + `&schema=${includeSchema}&data=${includeData}`;
        setSqlFileStatus(
            `Export started (${dialect.toUpperCase()} dialect). The download begins once the script is ready.`,
            'working');
        const anchor = document.createElement('a');
        anchor.href = url;
        anchor.rel = 'noopener';
        anchor.style.display = 'none';
        document.body.appendChild(anchor);
        anchor.click();
        anchor.remove();
    }

    async function readSqlImportFile(file) {
        sqlImportSelection = null;
        sqlImportStart?.setAttribute('disabled', 'disabled');
        if (!file) {
            if (sqlImportInfo) {
                sqlImportInfo.textContent = 'No file selected.';
            }
            return;
        }

        try {
            const text = await file.text();
            sqlImportSelection = { name: file.name, size: file.size, sql: text };
            if (sqlImportInfo) {
                const kb = Math.max(1, Math.round(file.size / 1024));
                sqlImportInfo.textContent = `${file.name} — ${kb} KB`;
            }

            sqlImportStart?.removeAttribute('disabled');
            setSqlFileStatus('', '');
        } catch (error) {
            sqlImportSelection = null;
            if (sqlImportInfo) {
                sqlImportInfo.textContent = 'The file could not be read.';
            }
            setSqlFileStatus(error instanceof Error ? error.message : 'The file could not be read.', 'error');
        }
    }

    async function importSqlFile() {
        if (!sqlImportSelection) {
            return;
        }

        if (!antiforgeryToken) {
            setSqlFileStatus('Missing antiforgery token. Reload the page.', 'error');
            return;
        }

        const target = document.querySelector('.studio-header__target')?.textContent?.trim() || 'the active database';
        const kb = Math.max(1, Math.round(sqlImportSelection.size / 1024));
        const confirmed = window.confirm(
            `Import ${sqlImportSelection.name} (${kb} KB) into ${target}?\n\n`
            + 'Statements run in order on the active connection and the import stops at the first error.');
        if (!confirmed) {
            return;
        }

        sqlImportStart?.setAttribute('disabled', 'disabled');
        setSqlFileStatus('Importing…', 'working');
        try {
            const response = await fetch('/api/import/sql', {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    RequestVerificationToken: antiforgeryToken
                },
                body: JSON.stringify({
                    fileName: sqlImportSelection.name,
                    sql: sqlImportSelection.sql,
                    confirmDestructive: true
                })
            });
            if (!response.ok) {
                setSqlFileStatus(await readError(response, 'The import failed.'), 'error');
                return;
            }

            const result = await response.json();
            if (result.success) {
                setSqlFileStatus(
                    `Imported ${Number(result.totalStatements) || 0} statement(s) in `
                    + `${Number(result.durationMs) || 0} ms (${Number(result.affectedRows) || 0} row(s) affected).`,
                    'success');
                await loadCatalog();
                return;
            }

            const index = Number(result.failedStatementIndex) || 0;
            const preview = result.failedStatementPreview ? ` Statement: ${result.failedStatementPreview}` : '';
            setSqlFileStatus(
                `Import stopped at statement ${index} of ${Number(result.totalStatements) || 0} `
                + `(${Number(result.executedStatements) || 0} executed): ${result.error || 'unknown error'}.${preview}`,
                'error');
            if ((Number(result.executedStatements) || 0) > 0) {
                await loadCatalog();
            }
        } catch (error) {
            setSqlFileStatus(error instanceof Error ? error.message : 'The import failed.', 'error');
        } finally {
            sqlImportStart?.removeAttribute('disabled');
        }
    }

    document.getElementById('studio-sqlfile-open')?.addEventListener('click', () => {
        setSqlFileStatus('', '');
        if (typeof sqlFileDialog?.showModal === 'function') {
            sqlFileDialog.showModal();
        }
    });
    document.getElementById('studio-sqlfile-close')?.addEventListener('click', () => sqlFileDialog?.close());
    document.getElementById('studio-sqlfile-cancel')?.addEventListener('click', () => sqlFileDialog?.close());
    sqlExportStart?.addEventListener('click', () => startSqlExport());
    sqlImportFile?.addEventListener('change', () => { void readSqlImportFile(sqlImportFile.files?.[0] || null); });
    sqlImportStart?.addEventListener('click', () => { void importSqlFile(); });
})();





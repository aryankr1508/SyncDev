import React, { useState, useRef, useCallback } from 'react';

/**
 * FileTreePanel - An ARIA tree role component for file management
 * Keyboard operable with ArrowUp/Down, Enter, Delete keys
 * Uses nested <ul>/<li> structure with role="tree", role="treeitem", role="group"
 */
const FileTreePanel = ({
    initialFiles = [],
    onSelect,
    onCreate,
    onDelete,
    canEdit = true
}) => {
    const [files, setFiles] = useState(initialFiles);
    const treeRef = useRef(null);

    // Render a file tree item
    const renderFileItem = (file, depth = 0) => {
        const fileName = file.path.replace(/^.*[\\/]/, ''); // basename
        const isDir = file.path.endsWith('/');
        const truncate = (str, maxLen = 40) => (str.length > maxLen ? `${str.slice(0, maxLen - 1)}…` : str);

        return (
            <li
                key={file.path}
                role="treeitem"
                aria-level={depth}
                data-path={file.path}
                onMouseDown={(e) => {
                    e.preventDefault();
                    onSelect?.(file.path);
                }}
            >
                <span style={{ paddingLeft: depth * 16, whiteSpace: 'nowrap' }}>
                    {isDir ? 'Folder' : 'File'} {truncate(fileName)}
                </span>
            </li>
        );
    };

    // Render a directory group
    const renderDirectoryGroup = (dirPath, depth = 0) => {
        const dirName = dirPath.replace(/^.*[\\/]/, '') || '/';
        return (
            <li
                key={dirPath + '/group'}
                role="group"
                aria-level={depth}
                style={{ paddingLeft: depth * 16, whiteSpace: 'nowrap' }}
            >
                <span>Folder {truncate(dirName)}</span>
                <ul style={{ marginLeft: 16 }}>{/* Children rendered separately */}</ul>
            </li>
        );
    };

    const handleKeyDown = useCallback((e) => {
        const target = e.target;
        if (!target || target.tagName !== 'LI') return;

        // Find the treeitem that was focused
        const treeitem = target.closest('[role="treeitem"]');
        if (!treeitem) return;

        const items = treeRef.current?.querySelectorAll('[role="treeitem"]');
        if (!items) return;

        const index = Array.from(items).indexOf(treeitem);

        if (e.key === 'ArrowDown') {
            e.preventDefault();
            if (index < items.length - 1 && onSelect) {
                onSelect(items[index + 1].getAttribute('data-path') || items[index + 1].textContent);
            }
        } else if (e.key === 'ArrowUp') {
            e.preventDefault();
            if (index > 0 && onSelect) {
                onSelect(items[index - 1].getAttribute('data-path') || items[index - 1].textContent);
            }
        } else if (e.key === 'Enter') {
            e.preventDefault();
            if (onSelect) {
                onSelect(treeitem.getAttribute('data-path') || treeitem.textContent);
            }
        } else if (e.key === 'Delete' && canEdit) {
            e.preventDefault();
            if (onDelete) {
                onDelete(treeitem.getAttribute('data-path') || treeitem.textContent);
            }
        }
    }, [onSelect, onDelete, canEdit]);

    return (
        <div
            role="tree"
            aria-multiselectable="false"
            ref={treeRef}
            onKeyDown={handleKeyDown}
            tabIndex={0}
            style={{
                width: '280px',
                height: '400px',
                border: '1px solid #ccc',
                borderRadius: '4px',
                padding: '8px',
                overflowY: 'auto',
                fontFamily: 'system-ui, sans-serif',
                display: 'flex',
                flexDirection: 'column'
            }}
        >
            <div
                role="toolbar"
                style={{
                    paddingBottom: '8px',
                    borderBottom: '1px solid #eee',
                    marginBottom: '8px',
                    display: 'flex',
                    justifyContent: 'space-between',
                    alignItems: 'center'
                }}
            >
                <span style={{ fontWeight: 'bold' }} role="button" onClick={() => onCreate?.()}>
                    + New file
                </span>
                <span>{files.length} {files.length !== 1 ? 'files' : 'file'}</span>
            </div>

            <ul
                role="group"
                style={{
                    display: 'flex',
                    flexDirection: 'column',
                    height: '300px',
                    overflowY: 'auto'
                }}
            >
                {files.map((file, idx) => renderFileItem(file, 1))}
            </ul>
        </div>
    );
};

export default FileTreePanel;
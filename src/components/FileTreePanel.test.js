import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import FileTreePanel from './FileTreePanel';

test('renders file tree with ARIA tree role', () => {
    const { container } = render(
        <FileTreePanel
            initialFiles={[
                { path: '/project/main.cs', selected: false },
                { path: '/project/utils/helpers.py', selected: false },
            ]}
        />
    );

    const tree = container.querySelector('[role="tree"]');
    expect(tree).toBeTruthy();
    expect(tree.getAttribute('role')).toBe('tree');
});

test('renders file items with treeitem role', () => {
    render(
        <FileTreePanel
            initialFiles={[
                { path: '/project/main.cs', selected: false },
            ]}
        />
    );

    const treeitem = screen.getByRole('treeitem', {
        name: /main\.cs/,
    });
    expect(treeitem).toBeTruthy();
    expect(treeitem.getAttribute('role')).toBe('treeitem');
});

test('keyboard ArrowDown navigates tree items', () => {
    const onSelect = jest.fn();
    render(
        <FileTreePanel
            initialFiles={[
                { path: '/project/main.cs', selected: false },
                { path: '/project/utils/helpers.py', selected: false },
            ]}
            onSelect={onSelect}
        />
    );

    const handleKeyDown = e => {
        if (e.key === 'ArrowDown') {
            // Trigger the second item selection
            fireEvent.keyDown(document.activeElement, { key: 'ArrowDown' });
        }
    };

    // Focus first item and press Down
    const firstItem = screen.getByRole('treeitem', { name: /main\.cs/ });
    firstItem.focus();
    fireEvent.keyDown(firstItem, { key: 'ArrowDown' });

    // After arrow down, the second item should be focused/selected
    // onSelect should have been called
    expect(onSelect).toHaveBeenCalled();
});

test('keyboard ArrowUp navigates tree items', () => {
    const onSelect = jest.fn();
    render(
        <FileTreePanel
            initialFiles={[
                { path: '/project/main.cs', selected: false },
                { path: '/project/utils/helpers.py', selected: false },
            ]}
            onSelect={onSelect}
        />
    );

    const lastItem = screen.getByRole('treeitem', { name: /helpers\.py/ });
    lastItem.focus();
    fireEvent.keyDown(lastItem, { key: 'ArrowUp' });

    // onSelect should have been called
    expect(onSelect).toHaveBeenCalled();
});

test('Enter key selects a file', () => {
    const onSelect = jest.fn();
    render(
        <FileTreePanel
            initialFiles={[
                { path: '/project/main.cs', selected: false },
            ]}
            onSelect={onSelect}
        />
    );

    const item = screen.getByRole('treeitem', { name: /main\.cs/ });
    item.focus();
    fireEvent.keyDown(item, { key: 'Enter' });

    expect(onSelect).toHaveBeenCalledWith('/project/main.cs');
});

test('Delete key deletes selected file when canEdit is true', () => {
    const onDelete = jest.fn();
    render(
        <FileTreePanel
            initialFiles={[
                { path: '/project/main.cs', selected: false },
            ]}
            onDelete={onDelete}
            canEdit={true}
        />
    );

    const item = screen.getByRole('treeitem', { name: /main\.cs/ });
    item.focus();
    fireEvent.keyDown(item, { key: 'Delete' });

    expect(onDelete).toHaveBeenCalledWith('/project/main.cs');
});

test('Delete key does not delete when canEdit is false', () => {
    const onDelete = jest.fn();
    render(
        <FileTreePanel
            initialFiles={[
                { path: '/project/main.cs', selected: false },
            ]}
            onDelete={onDelete}
            canEdit={false}
        />
    );

    const item = screen.getByRole('treeitem', { name: /main\.cs/ });
    item.focus();
    fireEvent.keyDown(item, { key: 'Delete' });

    expect(onDelete).not.toHaveBeenCalled();
});

test('renders new file button when onCreate is provided', () => {
    const onCreate = jest.fn();
    render(
        <FileTreePanel
            initialFiles={[]}
            onCreate={onCreate}
        />
    );

    const newFileBtn = screen.getByRole('button', { name: /new file/i });
    fireEvent.click(newFileBtn);
    expect(onCreate).toHaveBeenCalled();
});

test('displays file count', () => {
    render(
        <FileTreePanel
            initialFiles={[
                { path: '/project/main.cs', selected: false },
                { path: '/project/utils/helpers.py', selected: false },
                { path: '/project/readme.md', selected: false },
            ]}
        />
    );

    const fileCount = screen.getByText(/3 files/);
    expect(fileCount).toBeTruthy();
});

test('handles empty file list', () => {
    const { container } = render(
        <FileTreePanel
            initialFiles={[]}
        />
    );
    const tree = container.querySelector('[role="tree"]');
    expect(tree).toBeTruthy();
});
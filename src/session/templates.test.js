import { TEMPLATE_IDS, PROJECT_TEMPLATES } from './templates';

test('defines three starter project templates', () => {
    expect(TEMPLATE_IDS).toEqual(['console_csharp', 'python_package', 'js_node']);

    const templates = PROJECT_TEMPLATES;
    TEMPLATE_IDS.forEach((id) => {
        expect(templates[id]).toBeTruthy();
        expect(templates[id].path).toBeTruthy();
        expect(templates[id].content).toBeTruthy();
        expect(templates[id].language).toBeTruthy();
    });
});

test('each template has valid path, content, and language', () => {
    const templates = PROJECT_TEMPLATES;
    expect(templates.console_csharp.language).toBe('csharp');
    expect(templates.python_package.language).toBe('python');
    expect(templates.js_node.language).toBe('javascript');

    expect(templates.console_csharp.path).toContain('.cs');
    expect(templates.python_package.path).toContain('.py');
    expect(templates.js_node.path).toContain('.js');
});

test('console_csharp template is valid C#', () => {
    expect(PROJECT_TEMPLATES.console_csharp.content).toContain('using');
    expect(PROJECT_TEMPLATES.console_csharp.content).toContain('class Program');
    expect(PROJECT_TEMPLATES.console_csharp.content).toContain('Console.WriteLine');
});

test('python_package template is valid Python', () => {
    expect(PROJECT_TEMPLATES.python_package.content).toContain('def greet');
    expect(PROJECT_TEMPLATES.python_package.content).toContain('__version__');
    expect(PROJECT_TEMPLATES.python_package.content).toContain('if __name__');
});

test('js_node template is valid JavaScript', () => {
    expect(PROJECT_TEMPLATES.js_node.content).toContain('createServer');
    expect(PROJECT_TEMPLATES.js_node.content).toContain('http.createServer');
    expect(PROJECT_TEMPLATES.js_node.content).toContain('server.listen');
});
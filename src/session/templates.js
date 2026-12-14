export const PROJECT_TEMPLATES = Object.freeze({
    console_csharp: {
        path: 'Program.cs',
        content: '// C# Console template\nusing System; class Program { static void Main() { Console.WriteLine("Hello!"); } }',
        language: 'csharp'
    },
    python_package: {
        path: '__init__.py',
        content: '# Python package template \"\"\"A starter Python package for SyncDev rooms.\"\"\" __version__ = "0.1.0" def greet(name: str) -> str: return f"Hello, {name}!" if __name__ == "__main__": print(greet("world"))',
        language: 'python'
    },
    js_node: {
        path: 'index.js',
        content: '// JavaScript Node.js template "use strict"; const http = require("http"); const server = http.createServer((req, res) => { res.writeHead(200, { "Content-Type": "text/plain" }); res.end("Hello"); }); server.listen(3000, () => console.log("Running at http://localhost:3000/"));',
        language: 'javascript'
    }
}); export const TEMPLATE_IDS = Object.keys(PROJECT_TEMPLATES);
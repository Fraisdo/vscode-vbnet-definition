'use strict';

const vscode = require('vscode');
const path = require('node:path');
const fs = require('node:fs/promises');
const { spawn } = require('node:child_process');
const { createInterface } = require('node:readline');

const sourceFiles = '**/*.{vb,VB}';
const projectFiles = '**/*.{vbproj,VBPROJ}';
const ignored = '**/{.git,.vs,bin,obj,node_modules}/**';

function activate(context) {
    const output = vscode.window.createOutputChannel('VB.NET Definition');
    const servers = new Map();
    const projectLists = new Map();
    let revision = 0;
    let errorShown = false;

    function invalidate(uri) {
        if (uri && !/project\.assets\.json$/i.test(uri.path)
            && /\/(?:\.git|\.vs|bin|obj|node_modules)\//i.test(uri.path)) {
            return;
        }
        revision++;
        if (!uri || /\.vbproj$/i.test(uri.path)) {
            projectLists.clear();
        }
    }

    function reset() {
        invalidate();
        errorShown = false;
        for (const server of servers.values()) {
            server.dispose();
        }
        servers.clear();
    }

    const watcher = vscode.workspace.createFileSystemWatcher(
        '**/{*.vb,*.VB,*.cs,*.vbproj,*.VBPROJ,*.csproj,*.fsproj,*.props,*.targets,*.sln,*.slnx,global.json,project.assets.json}'
    );
    context.subscriptions.push(
        output,
        watcher,
        watcher.onDidCreate(invalidate),
        watcher.onDidChange(invalidate),
        watcher.onDidDelete(invalidate),
        vscode.workspace.onDidSaveTextDocument(document => {
            if (/\.(vb|cs|vbproj|csproj|props|targets)$/i.test(document.uri.path)) {
                invalidate(document.uri);
            }
        }),
        vscode.workspace.onDidChangeWorkspaceFolders(reset),
        vscode.commands.registerCommand('vbnetDefinition.reload', () => {
            reset();
            output.appendLine('Projets à recharger à la prochaine navigation.');
        }),
        { dispose: reset }
    );

    context.subscriptions.push(vscode.languages.registerDefinitionProvider(
        { scheme: 'file', pattern: sourceFiles },
        {
            async provideDefinition(document, position, token) {
                const file = document.uri.fsPath;
                const version = document.version;
                const folder = vscode.workspace.getWorkspaceFolder(document.uri);
                try {
                    if (folder && !projectLists.has(folder.uri.fsPath)) {
                        const search = vscode.workspace.findFiles(
                            new vscode.RelativePattern(folder, projectFiles), ignored);
                        projectLists.set(folder.uri.fsPath, search);
                        search.then(undefined, () => projectLists.delete(folder.uri.fsPath));
                    }
                    const nearby = await ancestorProjects(file, folder?.uri.fsPath);
                    const withinWorkspace = folder ? (await projectLists.get(folder.uri.fsPath) ?? []) : [];
                    const projects = [...new Set([...nearby, ...withinWorkspace.map(uri => uri.fsPath)])];
                    if (token.isCancellationRequested || document.version !== version) {
                        return;
                    }

                    // Use the nearest project's directory for SDK resolution via global.json.
                    const root = nearby.length ? path.dirname(nearby[0]) : folder?.uri.fsPath ?? path.dirname(file);
                    if (!servers.has(root)) {
                        const executable = context.asAbsolutePath(path.join('backend', 'VbDefinition.dll'));
                        const server = new DefinitionServer(root, executable, output,
                            closed => { if (servers.get(root) === closed) servers.delete(root); });
                        servers.set(root, server);
                    }
                    const openBuffers = vscode.workspace.textDocuments
                        .filter(doc => doc.uri.scheme === 'file' && (doc === document || doc.isDirty)
                            && /\.(vb|cs)$/i.test(doc.uri.path))
                        .map(doc => ({ file: doc.uri.fsPath, text: doc.getText() }));
                    const locations = await servers.get(root).define({
                        file,
                        offset: document.offsetAt(position),
                        revision,
                        projects,
                        buffers: openBuffers
                    }, token);
                    if (token.isCancellationRequested || document.version !== version) {
                        return;
                    }
                    return locations?.map(location => new vscode.Location(
                        vscode.Uri.file(location.file),
                        new vscode.Range(location.line, location.column, location.endLine, location.endColumn)
                    ));
                } catch (error) {
                    output.appendLine(String(error));
                    if (!errorShown && !token.isCancellationRequested) {
                        errorShown = true;
                        const choice = await vscode.window.showWarningMessage(
                            'VB.NET Definition : impossible de charger le moteur de navigation.',
                            'Voir le journal');
                        if (choice) output.show();
                    }
                }
            }
        }
    ));
}

async function ancestorProjects(file, boundary) {
    const projects = [];
    for (let directory = path.dirname(file); ; directory = path.dirname(directory)) {
        const entries = await fs.readdir(directory, { withFileTypes: true })
            .catch(error => {
                if (error.code === 'ENOENT' || error.code === 'EACCES' || error.code === 'EPERM') return [];
                throw error;
            });
        projects.push(...entries
            .filter(entry => (entry.isFile() || entry.isSymbolicLink()) && /\.vbproj$/i.test(entry.name))
            .map(entry => path.join(directory, entry.name)).sort());
        if (projects.length && !boundary) break;
        if (boundary && path.relative(directory, boundary) === '') break;
        if (path.dirname(directory) === directory) break;
    }
    return projects;
}

class DefinitionServer {
    constructor(root, executable, output, onClose) {
        this.sequence = 0;
        this.pending = new Map();
        this.onClose = onClose;
        this.child = spawn('dotnet', [executable], {
            cwd: root,
            stdio: ['pipe', 'pipe', 'pipe'],
            windowsHide: true
        });
        this.child.once('error', error => this.dispose(error));
        this.child.once('close', code => this.dispose(new Error(`Roslyn a quitté (code ${code}). Consulte le journal.`)));
        this.child.stdin.on('error', error => this.dispose(error));
        this.child.stderr.setEncoding('utf8').on('data', chunk => output.append(chunk));

        const lines = createInterface({ input: this.child.stdout });
        lines.on('line', line => {
            let response;
            try {
                response = JSON.parse(line);
            } catch {
                output.appendLine(line);
                return;
            }
            const finish = this.pending.get(response.id);
            finish?.(response.error ? new Error(response.error) : undefined, response.locations);
        });
    }

    define(request, token) {
        if (token.isCancellationRequested || this.closed) return Promise.resolve();
        const id = ++this.sequence;
        return new Promise((resolve, reject) => {
            const finish = (error, locations) => {
                this.pending.delete(id);
                clearTimeout(timeout);
                cancel.dispose();
                if (error) reject(error);
                else resolve(locations);
            };
            const cancel = token.onCancellationRequested(() => {
                finish();
                if (!this.closed) this.child.stdin.write(JSON.stringify({ cancel: id }) + '\n');
            });
            const timeout = setTimeout(() => {
                this.dispose(new Error('Le chargement Roslyn a dépassé 90 secondes.'));
            }, 90_000);
            this.pending.set(id, finish);
            this.child.stdin.write(JSON.stringify({ id, ...request }) + '\n');
        });
    }

    dispose(error) {
        if (this.closed) return;
        this.closed = true;
        this.onClose(this);
        this.child.stdin.destroy();
        this.child.kill();
        for (const finish of this.pending.values()) finish(error);
    }
}

exports.activate = activate;

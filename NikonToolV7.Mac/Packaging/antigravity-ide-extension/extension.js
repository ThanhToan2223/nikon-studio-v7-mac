const vscode = require('vscode');
const cp = require('child_process');
const path = require('path');
const fs = require('fs');
const net = require('net');

function getWorkspaceRoot() {
  const folders = vscode.workspace.workspaceFolders;
  if (!folders || folders.length === 0) return null;
  return folders[0].uri.fsPath;
}

function getActiveFilePath() {
  const editor = vscode.window.activeTextEditor;
  if (!editor || !editor.document || editor.document.uri.scheme !== 'file') return null;
  return editor.document.uri.fsPath;
}

function findRefreshScript(startDir) {
  if (!startDir) return null;
  let cur = startDir;
  for (let i = 0; i < 6 && cur; i++) {
    const p1 = path.join(cur, 'NikonToolV7.Mac', 'Packaging', 'lam_moi_ide.ps1');
    if (fs.existsSync(p1)) return p1;
    const p2 = path.join(cur, 'Packaging', 'lam_moi_ide.ps1');
    if (fs.existsSync(p2)) return p2;
    const parent = path.dirname(cur);
    if (parent === cur) break;
    cur = parent;
  }
  return null;
}

function parseCsproj(csprojPath) {
  try {
    const xml = fs.readFileSync(csprojPath, 'utf8');
    const getTag = (tag) => {
      const m = xml.match(new RegExp(`<${tag}>\\s*([^<]+?)\\s*</${tag}>`, 'i'));
      return m ? m[1].trim() : '';
    };
    const outputType = getTag('OutputType') || 'Library';
    const assemblyName = getTag('AssemblyName') || path.basename(csprojPath, '.csproj');
    const tfm = getTag('TargetFramework') || (getTag('TargetFrameworks').split(';')[0] || 'net9.0').trim();
    const isExe = /^(winexe|exe)$/i.test(outputType);
    const isAvalonia = /Avalonia/i.test(xml);
    const isWpf = /<UseWPF>\s*true\s*<\/UseWPF>/i.test(xml);
    const isWinExe = /^winexe$/i.test(outputType) || isWpf || isAvalonia;
    return {
      path: csprojPath,
      dir: path.dirname(csprojPath),
      name: path.basename(csprojPath, '.csproj'),
      assemblyName,
      outputType,
      tfm,
      isExe,
      isAvalonia,
      isWpf,
      isGui: isExe && isWinExe
    };
  } catch {
    return null;
  }
}

function listCsprojInDir(dir) {
  try {
    return fs.readdirSync(dir)
      .filter((f) => f.toLowerCase().endsWith('.csproj'))
      .map((f) => parseCsproj(path.join(dir, f)))
      .filter(Boolean);
  } catch {
    return [];
  }
}

function findNearestExecutableCsproj(startDir) {
  if (!startDir) return null;
  let cur = startDir;
  let fallbackAny = null;

  for (let i = 0; i < 6 && cur; i++) {
    const projects = listCsprojInDir(cur);
    const exeProj = projects.find((p) => p.isExe);
    if (exeProj) return exeProj;
    if (!fallbackAny && projects.length > 0) fallbackAny = projects[0];
    const parent = path.dirname(cur);
    if (parent === cur) break;
    cur = parent;
  }

  if (fallbackAny) {
    const parent = path.dirname(fallbackAny.dir);
    try {
      const subs = fs.readdirSync(parent, { withFileTypes: true }).filter((d) => d.isDirectory());
      for (const s of subs) {
        const exeProj = listCsprojInDir(path.join(parent, s.name)).find((p) => p.isExe);
        if (exeProj) return exeProj;
      }
    } catch { }
  }
  return fallbackAny;
}

function findAllWorkspaceCsprojs(root) {
  const results = [];
  if (!root || !fs.existsSync(root)) return results;

  const walk = (dir, depth) => {
    if (depth > 3) return;
    let entries;
    try {
      entries = fs.readdirSync(dir, { withFileTypes: true });
    } catch {
      return;
    }
    for (const e of entries) {
      if (e.isDirectory()) {
        if (/^(bin|obj|\.git|node_modules|dist|\.vs|\.agents|packages)$/i.test(e.name)) continue;
        walk(path.join(dir, e.name), depth + 1);
      } else if (e.name.toLowerCase().endsWith('.csproj')) {
        const info = parseCsproj(path.join(dir, e.name));
        if (info) results.push(info);
      }
    }
  };
  walk(root, 0);
  return results;
}

function findPhpWebRoot(startDir) {
  if (!startDir) return null;
  let cur = startDir;
  let best = null;
  for (let i = 0; i < 5 && cur; i++) {
    const hasConfig = fs.existsSync(path.join(cur, 'config.php'));
    const hasComposer = fs.existsSync(path.join(cur, 'composer.json'));
    const hasIndex = fs.existsSync(path.join(cur, 'index.php'));
    if (hasConfig || hasComposer) {
      best = cur;
      break;
    }
    if (hasIndex && !best) best = cur;
    const parent = path.dirname(cur);
    if (parent === cur) break;
    cur = parent;
  }
  return best || startDir;
}

function findNearestPackageJson(startDir) {
  if (!startDir) return null;
  let cur = startDir;
  for (let i = 0; i < 5 && cur; i++) {
    const pkg = path.join(cur, 'package.json');
    if (fs.existsSync(pkg)) {
      try {
        const data = JSON.parse(fs.readFileSync(pkg, 'utf8'));
        return { path: pkg, dir: cur, data };
      } catch {
        return null;
      }
    }
    const parent = path.dirname(cur);
    if (parent === cur) break;
    cur = parent;
  }
  return null;
}

function detectContext() {
  const activeFile = getActiveFilePath();
  const wsRoot = getWorkspaceRoot();
  const activeDir = activeFile ? path.dirname(activeFile) : wsRoot;
  const ext = activeFile ? path.extname(activeFile).toLowerCase() : '';

  let runTarget = null;

  if (activeFile) {
    if (ext === '.php') {
      const webRoot = findPhpWebRoot(activeDir);
      const folderName = path.basename(webRoot);
      const rel = path.relative(webRoot, activeFile).replace(/\\/g, '/');
      runTarget = {
        kind: 'php',
        label: `Chạy PHP (${folderName})`,
        tooltip: `Khởi chạy / mở PHP Server tại ${webRoot} (http://localhost:3000/${rel})`,
        webRoot,
        activeFile,
        relUrlPath: rel
      };
    } else if (['.cs', '.axaml', '.xaml', '.csproj', '.sln', '.props'].includes(ext)) {
      const csproj = ext === '.csproj' ? parseCsproj(activeFile) : findNearestExecutableCsproj(activeDir);
      if (csproj && csproj.isExe) {
        runTarget = {
          kind: 'dotnet',
          label: `Chạy ${csproj.name}`,
          tooltip: `Biên dịch & chạy dự án .NET: ${csproj.path}`,
          csproj
        };
      }
    } else if (ext === '.py') {
      runTarget = {
        kind: 'python',
        label: `Chạy ${path.basename(activeFile)}`,
        tooltip: `Chạy Python: ${activeFile}`,
        file: activeFile,
        cwd: activeDir
      };
    } else if (ext === '.ps1') {
      runTarget = {
        kind: 'powershell',
        label: `Chạy ${path.basename(activeFile)}`,
        tooltip: `Chạy PowerShell: ${activeFile}`,
        file: activeFile,
        cwd: activeDir
      };
    } else if (ext === '.bat' || ext === '.cmd') {
      runTarget = {
        kind: 'batch',
        label: `Chạy ${path.basename(activeFile)}`,
        tooltip: `Chạy Batch: ${activeFile}`,
        file: activeFile,
        cwd: activeDir
      };
    } else if (ext === '.html' || ext === '.htm') {
      runTarget = {
        kind: 'html',
        label: `Mở ${path.basename(activeFile)}`,
        tooltip: `Mở trang HTML trong trình duyệt: ${activeFile}`,
        file: activeFile
      };
    } else if (['.js', '.mjs', '.cjs', '.ts', '.tsx', '.jsx'].includes(ext)) {
      const pkg = findNearestPackageJson(activeDir);
      if (pkg && pkg.data && pkg.data.scripts && (pkg.data.scripts.dev || pkg.data.scripts.start)) {
        const scriptName = pkg.data.scripts.dev ? 'dev' : 'start';
        const projName = pkg.data.name || path.basename(pkg.dir);
        runTarget = {
          kind: 'npm',
          label: `Chạy ${projName}`,
          tooltip: `Chạy "npm run ${scriptName}" trong ${pkg.dir}`,
          cwd: pkg.dir,
          scriptName,
          pkg
        };
      } else if (['.js', '.mjs', '.cjs'].includes(ext)) {
        runTarget = {
          kind: 'node',
          label: `Chạy ${path.basename(activeFile)}`,
          tooltip: `Chạy Node.js: ${activeFile}`,
          file: activeFile,
          cwd: activeDir
        };
      }
    } else {
      const nearCsproj = findNearestExecutableCsproj(activeDir);
      if (nearCsproj && nearCsproj.isExe) {
        runTarget = {
          kind: 'dotnet',
          label: `Chạy ${nearCsproj.name}`,
          tooltip: `Biên dịch & chạy dự án .NET: ${nearCsproj.path}`,
          csproj: nearCsproj
        };
      }
    }
  }

  // Fallback to workspace root if no active file matched
  if (!runTarget && wsRoot) {
    const allCsprojs = findAllWorkspaceCsprojs(wsRoot).filter((p) => p.isExe);
    if (allCsprojs.length > 0) {
      const preferred = allCsprojs.find((p) => p.dir.toLowerCase() === wsRoot.toLowerCase()) || allCsprojs[0];
      runTarget = {
        kind: 'dotnet',
        label: `Chạy ${preferred.name}`,
        tooltip: `Biên dịch & chạy ${preferred.name} (chuyển tab sang project khác để tự đổi)`,
        csproj: preferred
      };
    } else if (fs.existsSync(path.join(wsRoot, 'index.php')) || fs.existsSync(path.join(wsRoot, 'config.php'))) {
      runTarget = {
        kind: 'php',
        label: `Chạy PHP (${path.basename(wsRoot)})`,
        tooltip: `Khởi chạy PHP Server tại ${wsRoot}`,
        webRoot: wsRoot,
        activeFile: null,
        relUrlPath: ''
      };
    } else {
      const pkg = findNearestPackageJson(wsRoot);
      if (pkg && pkg.data && pkg.data.scripts && (pkg.data.scripts.dev || pkg.data.scripts.start)) {
        const scriptName = pkg.data.scripts.dev ? 'dev' : 'start';
        const projName = pkg.data.name || path.basename(pkg.dir);
        runTarget = {
          kind: 'npm',
          label: `Chạy ${projName}`,
          tooltip: `Chạy "npm run ${scriptName}" trong ${pkg.dir}`,
          cwd: pkg.dir,
          scriptName,
          pkg
        };
      }
    }
  }

  // Build Fix Target based on detected context
  let fixTarget = {
    kind: 'generic',
    label: 'Làm mới IDE',
    tooltip: 'Khởi động lại Language Server đang hoạt động'
  };

  if (runTarget && runTarget.kind === 'dotnet') {
    const proj = runTarget.csproj;
    const macScript = proj.isAvalonia ? findRefreshScript(proj.dir) : null;
    fixTarget = {
      kind: 'dotnet',
      label: proj.isAvalonia ? 'Fix XAML Đỏ' : `Fix Đỏ (${proj.name})`,
      tooltip: `Build lại ${proj.name} và khởi động lại C# Language Server để hết gạch đỏ`,
      csproj: proj,
      macScript
    };
  } else if (runTarget && runTarget.kind === 'php') {
    fixTarget = {
      kind: 'php',
      label: 'Fix Đỏ (PHP)',
      tooltip: `Kiểm tra cú pháp PHP (php -l) & lập lại chỉ mục Intelephense cho ${path.basename(runTarget.webRoot)}`,
      webRoot: runTarget.webRoot,
      activeFile: runTarget.activeFile
    };
  } else if (runTarget && (runTarget.kind === 'npm' || runTarget.kind === 'node')) {
    fixTarget = {
      kind: 'js',
      label: 'Làm mới JS/TS',
      tooltip: 'Khởi động lại TypeScript / JavaScript Language Server'
    };
  } else if (runTarget && runTarget.kind === 'python') {
    fixTarget = {
      kind: 'python',
      label: 'Làm mới Python',
      tooltip: 'Khởi động lại Python Language Server'
    };
  }

  // Build Package / Deploy Target based on detected context
  let packTarget = null;
  if (runTarget && runTarget.kind === 'dotnet') {
    const proj = runTarget.csproj;
    const macScript = proj.isAvalonia ? findRefreshScript(proj.dir) : null;
    if (macScript) {
      packTarget = {
        kind: 'pack-mac',
        label: 'Đóng gói Mac',
        tooltip: 'Biên dịch & đóng gói 2 bản macOS (.app + .zip) cho Apple Silicon M1–M4 và Intel',
        script: macScript
      };
    } else {
      packTarget = {
        kind: 'pack-win',
        label: `Đóng gói ${proj.name}`,
        tooltip: `Xuất bản Release cho ${proj.name} (dotnet publish -c Release)`,
        csproj: proj
      };
    }
  } else if (runTarget && runTarget.kind === 'php') {
    packTarget = {
      kind: 'open-php',
      label: 'Mở Web Local',
      tooltip: `Mở trang web local http://localhost:3000/${runTarget.relUrlPath || ''}`,
      url: `http://localhost:3000/${runTarget.relUrlPath || ''}`
    };
  } else if (runTarget && runTarget.kind === 'npm' && runTarget.pkg && runTarget.pkg.data && runTarget.pkg.data.scripts && runTarget.pkg.data.scripts.build) {
    packTarget = {
      kind: 'npm-build',
      label: 'Build Web',
      tooltip: `Chạy "npm run build" trong ${runTarget.cwd}`,
      cwd: runTarget.cwd
    };
  }

  return { runTarget, fixTarget, packTarget };
}

function execAsync(cmd, args, cwd) {
  return new Promise((resolve) => {
    cp.execFile(cmd, args, { cwd, windowsHide: true, maxBuffer: 10 * 1024 * 1024 }, (err, stdout, stderr) => {
      resolve({ code: err ? (err.code || 1) : 0, stdout: stdout || '', stderr: stderr || '' });
    });
  });
}

function isPortOpen(port, host = '127.0.0.1') {
  return new Promise((resolve) => {
    const socket = new net.Socket();
    socket.setTimeout(500);
    socket.once('connect', () => { socket.destroy(); resolve(true); });
    socket.once('timeout', () => { socket.destroy(); resolve(false); });
    socket.once('error', () => { socket.destroy(); resolve(false); });
    socket.connect(port, host);
  });
}

function getOrCreateTerminal(name, cwd) {
  const existing = vscode.window.terminals.find((t) => t.name === name);
  if (existing) {
    existing.show(true);
    return existing;
  }
  const term = vscode.window.createTerminal({ name, cwd });
  term.show(true);
  return term;
}

async function runFirstAvailableCommands(candidates, output) {
  const allCommands = await vscode.commands.getCommands(true);
  let ran = false;
  for (const cmd of candidates) {
    if (allCommands.includes(cmd)) {
      try {
        output.appendLine(`[IDE] Đang chạy lệnh: ${cmd}`);
        await vscode.commands.executeCommand(cmd);
        ran = true;
      } catch (e) {
        output.appendLine(`[IDE] Bỏ qua ${cmd}: ${e.message}`);
      }
    }
  }
  return ran;
}

async function executeRunTarget(target, btnRun, output) {
  if (!target) {
    vscode.window.showWarningMessage('Chưa nhận diện được project hoặc file chạy được. Hãy mở 1 file code (.cs, .axaml, .php, .py, .js, .ps1, .html...).');
    return;
  }

  if (target.kind === 'dotnet') {
    const proj = target.csproj;
    if (!proj.isGui) {
      const term = getOrCreateTerminal(`Run: ${proj.name}`, proj.dir);
      term.sendText(`dotnet run --project "${proj.path}"`);
      return;
    }

    await vscode.window.withProgress(
      { location: vscode.ProgressLocation.Notification, title: `Đang biên dịch & mở ${proj.name}...`, cancellable: false },
      async () => {
        btnRun.text = `$(loading~spin) Đang mở ${proj.name}...`;
        await execAsync(
          'powershell.exe',
          ['-NoProfile', '-Command', `Get-Process -Name '${proj.assemblyName.replace(/'/g, "''")}' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue`],
          proj.dir
        );

        let res = await execAsync('dotnet', ['build', proj.path, '-c', 'Release', '--no-restore', '-v', 'minimal'], proj.dir);
        if (res.code !== 0 && /assets file|project\.assets\.json|restore/i.test(res.stdout + res.stderr)) {
          res = await execAsync('dotnet', ['build', proj.path, '-c', 'Release', '-v', 'minimal'], proj.dir);
        }

        if (res.code !== 0) {
          output.clear();
          output.appendLine(`=== Lỗi biên dịch ${proj.name} ===`);
          output.appendLine(res.stdout);
          output.appendLine(res.stderr);
          output.show(true);
          vscode.window.showErrorMessage(`Biên dịch ${proj.name} thất bại — xem chi tiết trong Output.`);
          return;
        }

        const exeCandidates = [
          path.join(proj.dir, 'bin', 'Release', proj.tfm, `${proj.assemblyName}.exe`),
          path.join(proj.dir, 'bin', 'Release', proj.tfm, 'win-x64', `${proj.assemblyName}.exe`)
        ];
        const exePath = exeCandidates.find((p) => fs.existsSync(p));
        if (exePath) {
          cp.spawn(exePath, [], { cwd: path.dirname(exePath), detached: true, stdio: 'ignore' }).unref();
        } else {
          const term = getOrCreateTerminal(`Run: ${proj.name}`, proj.dir);
          term.sendText(`dotnet run --project "${proj.path}" -c Release --no-build`);
        }
      }
    );
    return;
  }

  if (target.kind === 'php') {
    const port = 3000;
    const alreadyRunning = await isPortOpen(port);
    const relPath = target.relUrlPath ? `/${target.relUrlPath}` : '/';
    const url = `http://localhost:${port}${relPath}`;

    if (!alreadyRunning) {
      const term = getOrCreateTerminal(`PHP Server (${path.basename(target.webRoot)})`, target.webRoot);
      term.sendText(`php -S localhost:${port} -t "${target.webRoot}"`);
      setTimeout(() => vscode.env.openExternal(vscode.Uri.parse(url)), 1000);
      vscode.window.showInformationMessage(`Đã bật PHP Server tại ${url}`);
    } else {
      vscode.env.openExternal(vscode.Uri.parse(url));
      vscode.window.showInformationMessage(`PHP Server đang chạy sẵn — đã mở ${url}`);
    }
    return;
  }

  if (target.kind === 'python') {
    const term = getOrCreateTerminal(`Python: ${path.basename(target.file)}`, target.cwd);
    term.sendText(`python "${target.file}"`);
    return;
  }

  if (target.kind === 'powershell') {
    const term = getOrCreateTerminal(`PS: ${path.basename(target.file)}`, target.cwd);
    term.sendText(`powershell -NoProfile -ExecutionPolicy Bypass -File "${target.file}"`);
    return;
  }

  if (target.kind === 'batch') {
    const term = getOrCreateTerminal(`CMD: ${path.basename(target.file)}`, target.cwd);
    term.sendText(`& "${target.file}"`);
    return;
  }

  if (target.kind === 'node') {
    const term = getOrCreateTerminal(`Node: ${path.basename(target.file)}`, target.cwd);
    term.sendText(`node "${target.file}"`);
    return;
  }

  if (target.kind === 'npm') {
    const term = getOrCreateTerminal(`NPM: ${path.basename(target.cwd)}`, target.cwd);
    term.sendText(`npm run ${target.scriptName}`);
    return;
  }

  if (target.kind === 'html') {
    await vscode.env.openExternal(vscode.Uri.file(target.file));
  }
}

function activate(context) {
  const output = vscode.window.createOutputChannel('Smart Run, Fix & Package');

  const btnFix = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 100);
  btnFix.color = '#F4C150';
  btnFix.command = 'thanhtoanit.fixAvaloniaRed';

  const btnRun = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 99);
  btnRun.color = '#4CC2FF';
  btnRun.command = 'thanhtoanit.runMacV7';

  const btnPack = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 98);
  btnPack.color = '#4EC9B0';
  btnPack.command = 'thanhtoanit.packageMacV7';

  function refreshStatusBar() {
    const { runTarget, fixTarget, packTarget } = detectContext();

    btnFix.text = `$(sync) ${fixTarget.label}`;
    btnFix.tooltip = fixTarget.tooltip;
    btnFix.show();

    if (runTarget) {
      btnRun.text = `$(play) ${runTarget.label}`;
      btnRun.tooltip = runTarget.tooltip;
      btnRun.show();
    } else {
      btnRun.text = '$(play) Chạy Project';
      btnRun.tooltip = 'Mở 1 file code để tự nhận diện, hoặc bấm để chọn project';
      btnRun.show();
    }

    if (packTarget) {
      const icon = packTarget.kind === 'open-php' ? '$(globe)' : '$(package)';
      btnPack.text = `${icon} ${packTarget.label}`;
      btnPack.tooltip = packTarget.tooltip;
      btnPack.show();
    } else {
      btnPack.hide();
    }
  }

  refreshStatusBar();

  const cmdFix = vscode.commands.registerCommand('thanhtoanit.fixAvaloniaRed', async () => {
    const { fixTarget } = detectContext();
    await vscode.window.withProgress(
      { location: vscode.ProgressLocation.Notification, title: `Đang thực hiện: ${fixTarget.label}...`, cancellable: false },
      async (progress) => {
        btnFix.text = '$(loading~spin) Đang xử lý...';
        output.clear();
        output.appendLine(`=== ${fixTarget.label} ===`);

        let exitCode = 0;
        if (fixTarget.kind === 'dotnet') {
          let res;
          if (fixTarget.macScript) {
            progress.report({ message: 'Tái sinh *.g.cs (Debug & Release)...' });
            res = await execAsync('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', fixTarget.macScript], fixTarget.csproj.dir);
          } else {
            progress.report({ message: `Đang build ${fixTarget.csproj.name}...` });
            res = await execAsync('dotnet', ['build', fixTarget.csproj.path, '-c', 'Debug', '--no-restore', '-v', 'minimal'], fixTarget.csproj.dir);
            if (res.code !== 0 && /assets file|project\.assets\.json|restore/i.test(res.stdout + res.stderr)) {
              res = await execAsync('dotnet', ['build', fixTarget.csproj.path, '-c', 'Debug', '-v', 'minimal'], fixTarget.csproj.dir);
            }
          }
          exitCode = res.code;
          if (res.stdout) output.appendLine(res.stdout);
          if (res.stderr) output.appendLine(res.stderr);

          progress.report({ message: 'Khởi động lại C# Language Server...' });
          await runFirstAvailableCommands(['dotnet.restartServer', 'o.restart', 'csharp.restartLanguageServer'], output);
        } else if (fixTarget.kind === 'php') {
          if (fixTarget.activeFile) {
            progress.report({ message: 'Kiểm tra cú pháp PHP (php -l)...' });
            const res = await execAsync('php', ['-l', fixTarget.activeFile], fixTarget.webRoot);
            exitCode = res.code;
            if (res.stdout) output.appendLine(res.stdout);
            if (res.stderr) output.appendLine(res.stderr);
          }
          progress.report({ message: 'Lập lại chỉ mục Intelephense...' });
          await runFirstAvailableCommands(['intelephense.index.workspace'], output);
        } else if (fixTarget.kind === 'js') {
          await runFirstAvailableCommands(['typescript.restartTsServer'], output);
        } else if (fixTarget.kind === 'python') {
          await runFirstAvailableCommands(['python.analysis.restartLanguageServer', 'pyrefly.restartServer'], output);
        } else {
          await runFirstAvailableCommands(['dotnet.restartServer', 'o.restart', 'intelephense.index.workspace', 'typescript.restartTsServer'], output);
        }

        refreshStatusBar();
        if (exitCode === 0) {
          vscode.window.showInformationMessage(`✔ ${fixTarget.label} hoàn tất!`);
        } else {
          output.show(true);
          vscode.window.showErrorMessage(`${fixTarget.label} phát hiện lỗi — xem chi tiết trong Output.`);
        }
      }
    );
  });

  const cmdRun = vscode.commands.registerCommand('thanhtoanit.runMacV7', async () => {
    const { runTarget } = detectContext();
    try {
      await executeRunTarget(runTarget, btnRun, output);
    } finally {
      refreshStatusBar();
    }
  });

  const cmdPickAndRun = vscode.commands.registerCommand('thanhtoanit.pickAndRun', async () => {
    const wsRoot = getWorkspaceRoot();
    if (!wsRoot) {
      vscode.window.showWarningMessage('Chưa mở thư mục dự án trong Antigravity.');
      return;
    }

    const items = [];
    for (const p of findAllWorkspaceCsprojs(wsRoot).filter((x) => x.isExe)) {
      items.push({
        label: `$(play) ${p.name}`,
        description: path.relative(wsRoot, p.path),
        target: { kind: 'dotnet', label: `Chạy ${p.name}`, tooltip: p.path, csproj: p }
      });
    }
    if (fs.existsSync(path.join(wsRoot, 'index.php')) || fs.existsSync(path.join(wsRoot, 'config.php'))) {
      items.push({
        label: `$(globe) PHP Server (${path.basename(wsRoot)})`,
        description: 'http://localhost:3000',
        target: { kind: 'php', label: `Chạy PHP (${path.basename(wsRoot)})`, webRoot: wsRoot, relUrlPath: '' }
      });
    }

    if (items.length === 0) {
      vscode.window.showInformationMessage('Không tìm thấy project chạy được trong workspace hiện tại.');
      return;
    }

    const picked = await vscode.window.showQuickPick(items, { placeHolder: 'Chọn project muốn chạy ngay' });
    if (picked) {
      try {
        await executeRunTarget(picked.target, btnRun, output);
      } finally {
        refreshStatusBar();
      }
    }
  });

  const cmdPack = vscode.commands.registerCommand('thanhtoanit.packageMacV7', async () => {
    const { packTarget } = detectContext();
    if (!packTarget) {
      vscode.window.showWarningMessage('Project hiện tại chưa có cấu hình đóng gói.');
      return;
    }

    if (packTarget.kind === 'pack-mac') {
      const term = getOrCreateTerminal('Đóng gói macOS V7', path.dirname(packTarget.script));
      term.sendText(`powershell -NoProfile -ExecutionPolicy Bypass -File "${packTarget.script}" -AlsoPackageMac`);
      return;
    }

    if (packTarget.kind === 'pack-win') {
      const proj = packTarget.csproj;
      const outDir = path.join(proj.dir, 'dist_win');
      const term = getOrCreateTerminal(`Đóng gói ${proj.name}`, proj.dir);
      term.sendText(`dotnet publish "${proj.path}" -c Release -r win-x64 --self-contained false -o "${outDir}"`);
      return;
    }

    if (packTarget.kind === 'npm-build') {
      const term = getOrCreateTerminal('Build Web', packTarget.cwd);
      term.sendText('npm run build');
      return;
    }

    if (packTarget.kind === 'open-php') {
      await vscode.env.openExternal(vscode.Uri.parse(packTarget.url));
    }
  });

  context.subscriptions.push(
    btnFix,
    btnRun,
    btnPack,
    cmdFix,
    cmdRun,
    cmdPickAndRun,
    cmdPack,
    output,
    vscode.window.onDidChangeActiveTextEditor(() => refreshStatusBar()),
    vscode.workspace.onDidChangeWorkspaceFolders(() => refreshStatusBar())
  );
}

function deactivate() {}

module.exports = { activate, deactivate };

import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';

const TOKEN = (process.env.GH_TOKEN || '').trim();
const REPO_NAME = (process.env.GH_REPO || 'nikon-studio-v7-mac').trim();
const REPO_ROOT = path.resolve('f:/15 FILE TOOL/NIKON TOOL V7');
const DIST_DIR = path.resolve('f:/15 FILE TOOL/NIKON TOOL V7/NikonToolV7.Mac/dist');

if (!TOKEN) {
  console.error('Missing GH_TOKEN environment variable.');
  process.exit(1);
}

const HEADERS = {
  'Authorization': `Bearer ${TOKEN}`,
  'Accept': 'application/vnd.github+json',
  'User-Agent': 'NikonStudioV7-MacDMG-Builder',
  'X-GitHub-Api-Version': '2022-11-28',
  'Content-Type': 'application/json'
};

async function gh(method, endpoint, body = null) {
  const url = endpoint.startsWith('http') ? endpoint : `https://api.github.com${endpoint}`;
  const res = await fetch(url, {
    method,
    headers: HEADERS,
    body: body ? JSON.stringify(body) : undefined
  });
  const text = await res.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch {}
  return { status: res.status, ok: res.ok, json, text, headers: res.headers };
}

function collectUploadFiles() {
  const out = [];
  const includeDirs = ['.github', 'hinh', 'web_chon_anh', 'NikonToolV7.Mac'];
  const includeRootFiles = ['.gitignore'];

  for (const rf of includeRootFiles) {
    const full = path.join(REPO_ROOT, rf);
    if (fs.existsSync(full)) out.push({ full, rel: rf });
  }

  function walk(dir) {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, entry.name);
      const rel = path.relative(REPO_ROOT, full).replace(/\\/g, '/');
      if (entry.isDirectory()) {
        if (entry.name === 'bin' || entry.name === 'obj' || entry.name === 'dist' || entry.name === '.vs') continue;
        walk(full);
      } else if (entry.isFile()) {
        out.push({ full, rel });
      }
    }
  }

  for (const d of includeDirs) {
    const full = path.join(REPO_ROOT, d);
    if (fs.existsSync(full)) walk(full);
  }
  return out;
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function main() {
  // 1. Verify user
  const me = await gh('GET', '/user');
  if (!me.ok) {
    console.error('GitHub auth failed:', me.status, me.text);
    process.exit(1);
  }
  const owner = me.json.login;
  console.log(`[1/6] Đã kết nối GitHub: ${owner}`);

  // 2. Ensure private repo exists
  let repo = await gh('GET', `/repos/${owner}/${REPO_NAME}`);
  if (repo.status === 404) {
    console.log(`[2/6] Đang tạo kho lưu trữ kín (Private): ${owner}/${REPO_NAME}...`);
    repo = await gh('POST', '/user/repos', {
      name: REPO_NAME,
      private: true,
      auto_init: true,
      description: 'Nikon Studio Tool V7 - macOS DMG Builder'
    });
    if (!repo.ok) {
      console.error('Tạo repo thất bại:', repo.status, repo.text);
      process.exit(1);
    }
    await sleep(3000);
  } else if (!repo.ok) {
    console.error('Lỗi kiểm tra repo:', repo.status, repo.text);
    process.exit(1);
  } else {
    console.log(`[2/6] Sử dụng lại kho lưu trữ: ${owner}/${REPO_NAME}`);
  }

  const defaultBranch = repo.json.default_branch || 'main';

  // Wait for ref to exist; if repo is empty (409), seed README.md to initialize default branch
  let refRes = await gh('GET', `/repos/${owner}/${REPO_NAME}/git/ref/heads/${defaultBranch}`);
  if (refRes.status === 409 || refRes.status === 404) {
    console.log(`      Repo đang trống — đang khởi tạo nhánh ${defaultBranch} bằng README.md...`);
    const initRes = await gh('PUT', `/repos/${owner}/${REPO_NAME}/contents/README.md`, {
      message: 'Initial commit',
      content: Buffer.from('# Nikon Studio Tool V7 (macOS Edition)\n').toString('base64'),
      branch: defaultBranch
    });
    if (!initRes.ok) {
      console.error('Không khởi tạo được repo trống:', initRes.status, initRes.text);
      process.exit(1);
    }
    await sleep(2000);
    refRes = await gh('GET', `/repos/${owner}/${REPO_NAME}/git/ref/heads/${defaultBranch}`);
  }
  if (!refRes || !refRes.ok) {
    console.error('Không đọc được branch mặc định:', refRes?.status, refRes?.text);
    process.exit(1);
  }
  const baseCommitSha = refRes.json.object.sha;

  // 3. Upload all clean source files directly from workspace as Git blobs and build 1 atomic commit
  const files = collectUploadFiles();
  console.log(`[3/6] Đang đẩy ${files.length} tệp mã nguồn lên nhánh ${defaultBranch}...`);

  const treeEntries = [];
  for (let i = 0; i < files.length; i++) {
    const f = files[i];
    const buf = fs.readFileSync(f.full);
    const blob = await gh('POST', `/repos/${owner}/${REPO_NAME}/git/blobs`, {
      content: buf.toString('base64'),
      encoding: 'base64'
    });
    if (!blob.ok) {
      console.error(`Lỗi tạo blob cho ${f.rel}:`, blob.status, blob.text);
      process.exit(1);
    }
    const mode = f.rel.endsWith('.sh') ? '100755' : '100644';
    treeEntries.push({
      path: f.rel,
      mode,
      type: 'blob',
      sha: blob.json.sha
    });
  }

  const treeRes = await gh('POST', `/repos/${owner}/${REPO_NAME}/git/trees`, {
    tree: treeEntries
  });
  if (!treeRes.ok) {
    console.error('Lỗi tạo tree:', treeRes.status, treeRes.text);
    process.exit(1);
  }

  const commitRes = await gh('POST', `/repos/${owner}/${REPO_NAME}/git/commits`, {
    message: 'Build Nikon Studio Tool V7 macOS (.dmg & .zip)',
    tree: treeRes.json.sha,
    parents: [baseCommitSha]
  });
  if (!commitRes.ok) {
    console.error('Lỗi tạo commit:', commitRes.status, commitRes.text);
    process.exit(1);
  }

  const updRef = await gh('PATCH', `/repos/${owner}/${REPO_NAME}/git/refs/heads/${defaultBranch}`, {
    sha: commitRes.json.sha,
    force: true
  });
  if (!updRef.ok) {
    console.error('Lỗi cập nhật nhánh:', updRef.status, updRef.text);
    process.exit(1);
  }
  console.log(`      Đã commit thành công: ${commitRes.json.sha.slice(0, 7)}`);

  // 4. Trigger GitHub Actions workflow on macos-latest
  console.log('[4/6] Đang kích hoạt máy Mac thật trên GitHub Actions (macos-latest)...');
  await sleep(3000);
  const dispatch = await gh(
    'POST',
    `/repos/${owner}/${REPO_NAME}/actions/workflows/build-macos.yml/dispatches`,
    { ref: defaultBranch, inputs: { release_tag: 'v7.0.0' } }
  );
  if (!dispatch.ok) {
    console.error('Lỗi kích hoạt workflow:', dispatch.status, dispatch.text);
    console.error('Kiểm tra xem token đã tích đủ quyền "repo" và "workflow" chưa.');
    process.exit(1);
  }

  // Find the newly triggered run
  let runId = null;
  for (let i = 0; i < 12; i++) {
    await sleep(3000);
    const runs = await gh('GET', `/repos/${owner}/${REPO_NAME}/actions/workflows/build-macos.yml/runs?per_page=5`);
    if (runs.ok && runs.json?.workflow_runs?.length > 0) {
      const latest = runs.json.workflow_runs[0];
      if (latest.status !== 'completed' || latest.head_sha === commitRes.json.sha) {
        runId = latest.id;
        console.log(`      Workflow Run #${runId}: ${latest.html_url}`);
        break;
      }
    }
  }
  if (!runId) {
    console.error('Không tìm thấy Workflow Run sau khi kích hoạt.');
    process.exit(1);
  }

  // 5. Poll until completion
  console.log('[5/6] Đang chờ máy Mac biên dịch & đóng gói .dmg (thường mất 2–4 phút)...');
  let conclusion = null;
  for (let i = 0; i < 60; i++) {
    await sleep(10000);
    const r = await gh('GET', `/repos/${owner}/${REPO_NAME}/actions/runs/${runId}`);
    if (!r.ok) continue;
    const st = r.json.status;
    conclusion = r.json.conclusion;
    const jobs = await gh('GET', `/repos/${owner}/${REPO_NAME}/actions/runs/${runId}/jobs`);
    const summary = (jobs.json?.jobs || []).map(j => `${j.name}:${j.conclusion || j.status}`).join(' | ');
    console.log(`      [${new Date().toLocaleTimeString()}] ${st} -> ${summary}`);
    if (st === 'completed') break;
  }

  if (conclusion !== 'success') {
    console.error(`Build kết thúc với trạng thái: ${conclusion}`);
    const jobs = await gh('GET', `/repos/${owner}/${REPO_NAME}/actions/runs/${runId}/jobs`);
    for (const j of (jobs.json?.jobs || [])) {
      console.error(`Job ${j.name}: ${j.conclusion}`);
      for (const s of (j.steps || [])) {
        if (s.conclusion === 'failure') console.error(`  FAILED STEP: ${s.name}`);
      }
    }
    process.exit(1);
  }

  // 6. Download artifacts (.dmg & .zip) directly into dist/
  console.log('[6/6] Đang tải 2 gói .dmg chuẩn Apple về máy...');
  const arts = await gh('GET', `/repos/${owner}/${REPO_NAME}/actions/runs/${runId}/artifacts`);
  if (!arts.ok || !arts.json?.artifacts?.length) {
    console.error('Không thấy artifacts:', arts.status, arts.text);
    process.exit(1);
  }

  const tmpDir = path.join(DIST_DIR, '_gh_artifacts_tmp');
  fs.rmSync(tmpDir, { recursive: true, force: true });
  fs.mkdirSync(tmpDir, { recursive: true });

  for (const art of arts.json.artifacts) {
    console.log(`      Tải artifact: ${art.name} (${(art.size_in_bytes / 1048576).toFixed(2)} MB)...`);
    const dlRes = await fetch(art.archive_download_url, {
      headers: {
        'Authorization': `Bearer ${TOKEN}`,
        'Accept': 'application/vnd.github+json',
        'User-Agent': 'NikonStudioV7-MacDMG-Builder'
      },
      redirect: 'follow'
    });
    if (!dlRes.ok) {
      console.error('Lỗi tải artifact:', dlRes.status);
      process.exit(1);
    }
    const zipBuf = Buffer.from(await dlRes.arrayBuffer());
    const artZip = path.join(tmpDir, `${art.name}.zip`);
    fs.writeFileSync(artZip, zipBuf);

    // Extract artifact zip directly into DIST_DIR
    execFileSync('powershell.exe', [
      '-NoProfile', '-Command',
      `Expand-Archive -Path '${artZip}' -DestinationPath '${DIST_DIR}' -Force`
    ], { stdio: 'inherit' });
  }

  fs.rmSync(tmpDir, { recursive: true, force: true });
  console.log('\n=== HOÀN TẤT! Đã tải file .dmg & .zip chuẩn Apple về thư mục dist ===');
  for (const f of fs.readdirSync(DIST_DIR)) {
    if (f.endsWith('.dmg') || f.endsWith('.zip')) {
      const sz = (fs.statSync(path.join(DIST_DIR, f)).size / 1048576).toFixed(2);
      console.log(`  ✔ ${f} (${sz} MB)`);
    }
  }
}

main().catch((err) => {
  console.error('FATAL:', err);
  process.exit(1);
});

<?php
/**
 * Nikon Studio Tool v4.0 - Client Photo Proofing & Selection Web Portal
 * Single-file PHP Gallery + API (Zero Database Required)
 * Upload this file to your hosting (e.g. https://rolieu.io.vn/chon_anh/index.php)
 */

header('Access-Control-Allow-Origin: *');
header('Access-Control-Allow-Methods: GET, POST, OPTIONS');
header('Access-Control-Allow-Headers: Content-Type');
if ($_SERVER['REQUEST_METHOD'] === 'OPTIONS') {
    http_response_code(200);
    exit;
}

define('ALBUMS_DIR', __DIR__ . '/albums');
if (!is_dir(ALBUMS_DIR)) {
    @mkdir(ALBUMS_DIR, 0755, true);
}

// Clean up expired albums opportunistically (max 5 per request)
cleanupExpiredAlbums();

$api = isset($_GET['api']) ? trim($_GET['api']) : '';
if ($api !== '') {
    handleApi($api);
    exit;
}

$albumId = isset($_GET['id']) ? preg_replace('/[^a-zA-Z0-9_-]/', '', $_GET['id']) : '';
if ($albumId === '') {
    renderInfoPage('Nikon Studio - Cổng Chọn Ảnh Khách Hàng', 'Vui lòng mở đúng đường dẫn Album do Studio cung cấp.');
    exit;
}

$meta = loadAlbumMeta($albumId);
if ($meta === null) {
    renderInfoPage('Album không tồn tại', 'Đường dẫn này không tồn tại hoặc đã bị Studio thu hồi/xóa.');
    exit;
}

if (!empty($meta['expires_at']) && time() > intval($meta['expires_at'])) {
    deleteDirRecursive(ALBUMS_DIR . '/' . $albumId);
    renderInfoPage('Link đã hết hạn', 'Thời hạn chọn ảnh cho Album này đã kết thúc. Vui lòng liên hệ Studio để được cấp lại link mới.');
    exit;
}

renderGalleryPage($albumId, $meta);
exit;

// ==================== API HANDLERS ====================
function handleApi($api) {
    header('Content-Type: application/json; charset=utf-8');

    if ($api === 'ping') {
        echo json_encode(['ok' => true, 'app' => 'NikonStudioProofing', 'time' => time()]);
        return;
    }

    if ($api === 'create') {
        $raw = file_get_contents('php://input');
        $body = json_decode($raw, true);
        if (!is_array($body)) $body = $_POST;

        $title = trim($body['title'] ?? 'Album Studio');
        $hours = intval($body['expiry_hours'] ?? 168);
        if ($hours <= 0 || $hours > 168) $hours = 168;
        $albumId = substr(bin2hex(random_bytes(5)), 0, 8);
        $secret = bin2hex(random_bytes(12));

        $albumPath = ALBUMS_DIR . '/' . $albumId;
        @mkdir($albumPath . '/photos', 0755, true);

        $expiresAt = $hours > 0 ? (time() + $hours * 3600) : 0;
        $meta = [
            'id' => $albumId,
            'secret' => $secret,
            'title' => $title,
            'created_at' => time(),
            'expires_at' => $expiresAt,
            'photos' => []
        ];
        file_put_contents($albumPath . '/meta.json', json_encode($meta, JSON_UNESCAPED_UNICODE | JSON_PRETTY_PRINT));

        $scheme = (!empty($_SERVER['HTTPS']) && $_SERVER['HTTPS'] !== 'off') ? 'https' : 'http';
        $host = $_SERVER['HTTP_HOST'] ?? '';
        $basePath = rtrim(dirname($_SERVER['SCRIPT_NAME']), '/\\');
        $shareUrl = $scheme . '://' . $host . $basePath . '/?id=' . $albumId;

        echo json_encode([
            'ok' => true,
            'id' => $albumId,
            'secret' => $secret,
            'expires_at' => $expiresAt,
            'share_url' => $shareUrl
        ], JSON_UNESCAPED_UNICODE);
        return;
    }

    if ($api === 'upload') {
        $albumId = preg_replace('/[^a-zA-Z0-9_-]/', '', $_POST['id'] ?? '');
        $secret = trim($_POST['secret'] ?? '');
        $meta = loadAlbumMeta($albumId);
        if ($meta === null || !hash_equals($meta['secret'], $secret)) {
            http_response_code(403);
            echo json_encode(['ok' => false, 'error' => 'Invalid album or secret']);
            return;
        }

        if (empty($_FILES['file']) || $_FILES['file']['error'] !== UPLOAD_ERR_OK) {
            http_response_code(400);
            echo json_encode(['ok' => false, 'error' => 'Missing file upload']);
            return;
        }

        $origName = basename($_POST['filename'] ?? $_FILES['file']['name']);
        $safeName = preg_replace('/[^a-zA-Z0-9._\-\(\) ]/', '_', $origName);
        $dest = ALBUMS_DIR . '/' . $albumId . '/photos/' . $safeName;

        if (!move_uploaded_file($_FILES['file']['tmp_name'], $dest)) {
            http_response_code(500);
            echo json_encode(['ok' => false, 'error' => 'Failed to save uploaded photo']);
            return;
        }

        if (!in_array($safeName, $meta['photos'], true)) {
            $meta['photos'][] = $safeName;
            file_put_contents(ALBUMS_DIR . '/' . $albumId . '/meta.json', json_encode($meta, JSON_UNESCAPED_UNICODE | JSON_PRETTY_PRINT));
        }

        echo json_encode(['ok' => true, 'file' => $safeName]);
        return;
    }

    if ($api === 'register_photos') {
        $raw = file_get_contents('php://input');
        $body = json_decode($raw, true);
        $albumId = preg_replace('/[^a-zA-Z0-9_-]/', '', $body['id'] ?? '');
        $secret = trim($body['secret'] ?? '');
        $meta = loadAlbumMeta($albumId);
        if ($meta === null || !hash_equals($meta['secret'], $secret)) {
            http_response_code(403);
            echo json_encode(['ok' => false, 'error' => 'Invalid album or secret']);
            return;
        }

        if (!empty($body['drive_folder_id'])) {
            $meta['drive_folder_id'] = trim($body['drive_folder_id']);
        }
        $incoming = is_array($body['photos'] ?? null) ? $body['photos'] : [];
        foreach ($incoming as $p) {
            if (is_array($p) && !empty($p['name']) && !empty($p['drive_id'])) {
                $meta['photos'][] = ['name' => $p['name'], 'drive_id' => $p['drive_id']];
            }
        }
        file_put_contents(ALBUMS_DIR . '/' . $albumId . '/meta.json', json_encode($meta, JSON_UNESCAPED_UNICODE | JSON_PRETTY_PRINT));
        echo json_encode(['ok' => true, 'count' => count($meta['photos'])]);
        return;
    }

    if ($api === 'submit') {
        $albumId = preg_replace('/[^a-zA-Z0-9_-]/', '', $_GET['id'] ?? '');
        $meta = loadAlbumMeta($albumId);
        if ($meta === null) {
            http_response_code(404);
            echo json_encode(['ok' => false, 'error' => 'Album not found']);
            return;
        }
        if (!empty($meta['expires_at']) && time() > intval($meta['expires_at'])) {
            http_response_code(410);
            echo json_encode(['ok' => false, 'error' => 'Album expired']);
            return;
        }

        $raw = file_get_contents('php://input');
        $body = json_decode($raw, true);
        if (!is_array($body)) {
            http_response_code(400);
            echo json_encode(['ok' => false, 'error' => 'Invalid JSON']);
            return;
        }

        $picks = is_array($body['picks'] ?? null) ? $body['picks'] : [];
        $sub = [
            'clientName' => trim($body['clientName'] ?? 'Khách hàng'),
            'submittedAt' => date('Y-m-d H:i:s'),
            'picks' => $picks
        ];
        file_put_contents(ALBUMS_DIR . '/' . $albumId . '/picks.json', json_encode($sub, JSON_UNESCAPED_UNICODE | JSON_PRETTY_PRINT));
        echo json_encode(['ok' => true, 'count' => count($picks)]);
        return;
    }

    if ($api === 'picks') {
        $albumId = preg_replace('/[^a-zA-Z0-9_-]/', '', $_GET['id'] ?? '');
        $secret = trim($_GET['secret'] ?? '');
        $meta = loadAlbumMeta($albumId);
        if ($meta === null || !hash_equals($meta['secret'], $secret)) {
            http_response_code(403);
            echo json_encode(['ok' => false, 'error' => 'Invalid album or secret']);
            return;
        }

        $picksFile = ALBUMS_DIR . '/' . $albumId . '/picks.json';
        if (!file_exists($picksFile)) {
            echo json_encode(['ok' => true, 'has_picks' => false, 'clientName' => '', 'submittedAt' => '', 'picks' => []]);
            return;
        }
        $sub = json_decode(file_get_contents($picksFile), true);
        echo json_encode([
            'ok' => true,
            'has_picks' => true,
            'clientName' => $sub['clientName'] ?? 'Khách hàng',
            'submittedAt' => $sub['submittedAt'] ?? '',
            'picks' => $sub['picks'] ?? []
        ], JSON_UNESCAPED_UNICODE);
        return;
    }

    if ($api === 'delete') {
        $raw = file_get_contents('php://input');
        $body = json_decode($raw, true);
        $albumId = preg_replace('/[^a-zA-Z0-9_-]/', '', $body['id'] ?? $_POST['id'] ?? '');
        $secret = trim($body['secret'] ?? $_POST['secret'] ?? '');
        $meta = loadAlbumMeta($albumId);
        if ($meta === null) {
            echo json_encode(['ok' => true, 'deleted' => true]);
            return;
        }
        if (!hash_equals($meta['secret'], $secret)) {
            http_response_code(403);
            echo json_encode(['ok' => false, 'error' => 'Forbidden']);
            return;
        }

        deleteDirRecursive(ALBUMS_DIR . '/' . $albumId);
        echo json_encode(['ok' => true, 'deleted' => true]);
        return;
    }

    http_response_code(400);
    echo json_encode(['ok' => false, 'error' => 'Unknown API']);
}

function loadAlbumMeta($albumId) {
    if ($albumId === '') return null;
    $metaPath = ALBUMS_DIR . '/' . $albumId . '/meta.json';
    if (!file_exists($metaPath)) return null;
    $data = json_decode(file_get_contents($metaPath), true);
    return is_array($data) ? $data : null;
}

function cleanupExpiredAlbums() {
    if (!is_dir(ALBUMS_DIR)) return;
    $dirs = @scandir(ALBUMS_DIR);
    if (!is_array($dirs)) return;
    $cleaned = 0;
    foreach ($dirs as $d) {
        if ($d === '.' || $d === '..') continue;
        $meta = loadAlbumMeta($d);
        if ($meta !== null && !empty($meta['expires_at']) && time() > intval($meta['expires_at'])) {
            deleteDirRecursive(ALBUMS_DIR . '/' . $d);
            $cleaned++;
            if ($cleaned >= 5) break;
        }
    }
}

function deleteDirRecursive($dir) {
    if (!is_dir($dir)) return;
    $items = @scandir($dir);
    if (is_array($items)) {
        foreach ($items as $item) {
            if ($item === '.' || $item === '..') continue;
            $p = $dir . '/' . $item;
            if (is_dir($p)) deleteDirRecursive($p);
            else @unlink($p);
        }
    }
    @rmdir($dir);
}

function renderInfoPage($title, $msg) {
    $t = htmlspecialchars($title, ENT_QUOTES, 'UTF-8');
    $m = htmlspecialchars($msg, ENT_QUOTES, 'UTF-8');
    echo "<!DOCTYPE html><html lang='vi'><head><meta charset='utf-8'/><meta name='viewport' content='width=device-width,initial-scale=1'/><title>{$t}</title>
    <link rel='preconnect' href='https://fonts.googleapis.com'><link href='https://fonts.googleapis.com/css2?family=Cormorant+Garamond:wght@600;700&family=Be+Vietnam+Pro:wght@400;500;600&display=swap' rel='stylesheet'>
    <style>
      body{background:#faf8f5;color:#2c2623;font-family:'Be Vietnam Pro','Segoe UI',sans-serif;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;padding:24px;}
      .box{background:#ffffff;border:1px solid #eadfce;border-radius:16px;padding:40px 32px;max-width:460px;text-align:center;box-shadow:0 16px 40px rgba(44,38,35,0.06);}
      .orn{color:#b8924a;font-size:22px;letter-spacing:6px;margin-bottom:10px;}
      h2{font-family:'Cormorant Garamond',Georgia,serif;font-size:28px;color:#2c2623;margin:0 0 12px;}
      p{color:#6f665f;line-height:1.65;font-size:14.5px;margin:0;}
    </style></head>
    <body><div class='box'><div class='orn'>✦</div><h2>{$t}</h2><p>{$m}</p></div></body></html>";
}

function renderGalleryPage($albumId, $meta) {
    $safeTitle = htmlspecialchars($meta['title'] ?? 'Wedding Album', ENT_QUOTES, 'UTF-8');
    $photosJson = json_encode(array_values($meta['photos'] ?? []), JSON_UNESCAPED_UNICODE);
    $expText = !empty($meta['expires_at'])
        ? ('Hạn chọn ảnh đến ' . date('d/m/Y H:i', intval($meta['expires_at'])))
        : 'Bộ sưu tập chọn ảnh trực tuyến';
?>
<!DOCTYPE html>
<html lang="vi">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width, initial-scale=1.0"/>
<title><?= $safeTitle ?> — Wedding Studio Gallery</title>
<link rel="preconnect" href="https://fonts.googleapis.com">
<link href="https://fonts.googleapis.com/css2?family=Cormorant+Garamond:ital,wght@0,600;0,700;1,600&family=Be+Vietnam+Pro:wght@400;500;600;700&display=swap" rel="stylesheet">
<style>
  :root {
    --bg: #faf8f5;
    --surface: #ffffff;
    --surface-soft: #f3efe8;
    --border: #e6ddd0;
    --gold: #b8924a;
    --gold-dark: #9a7634;
    --gold-soft: #f6efe2;
    --text: #2a2420;
    --muted: #786f67;
    --rose: #c95b6b;
    --green: #2d7a4f;
  }
  * { box-sizing: border-box; margin: 0; padding: 0; }
  body {
    background: var(--bg);
    color: var(--text);
    font-family: 'Be Vietnam Pro', 'Segoe UI', system-ui, sans-serif;
    padding-bottom: 100px;
    -webkit-font-smoothing: antialiased;
  }

  /* Hero Wedding Header */
  .hero {
    background: linear-gradient(180deg, #fffdf9 0%, #faf8f5 100%);
    border-bottom: 1px solid var(--border);
    padding: 36px 20px 26px;
    text-align: center;
  }
  .hero-kicker {
    font-size: 11px;
    font-weight: 600;
    letter-spacing: 3.5px;
    text-transform: uppercase;
    color: var(--gold);
    margin-bottom: 8px;
  }
  .hero h1 {
    font-family: 'Cormorant Garamond', Georgia, serif;
    font-size: clamp(28px, 5vw, 44px);
    font-weight: 700;
    color: var(--text);
    line-height: 1.15;
    margin-bottom: 10px;
  }
  .hero-ornament {
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 12px;
    margin: 0 auto 12px;
    max-width: 220px;
    color: var(--gold);
    font-size: 13px;
  }
  .hero-ornament::before, .hero-ornament::after {
    content: '';
    flex: 1;
    height: 1px;
    background: linear-gradient(90deg, transparent, var(--gold), transparent);
  }
  .hero-sub {
    font-size: 13.5px;
    color: var(--muted);
  }

  /* Sticky Glass Filter Bar */
  .toolbar {
    position: sticky;
    top: 0;
    z-index: 30;
    background: rgba(250, 248, 245, 0.9);
    backdrop-filter: blur(12px);
    border-bottom: 1px solid var(--border);
    padding: 12px 20px;
  }
  .toolbar-inner {
    max-width: 1420px;
    margin: 0 auto;
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
  }
  .tabs { display: flex; gap: 8px; flex-wrap: wrap; }
  .tab {
    background: var(--surface);
    color: var(--text);
    border: 1px solid var(--border);
    padding: 8px 16px;
    border-radius: 999px;
    font-size: 13px;
    font-weight: 500;
    cursor: pointer;
    transition: all 0.2s ease;
  }
  .tab:hover { border-color: var(--gold); color: var(--gold-dark); }
  .tab.active {
    background: var(--gold);
    color: #fff;
    border-color: var(--gold);
    font-weight: 600;
    box-shadow: 0 4px 12px rgba(184, 146, 74, 0.28);
  }
  .controls { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .search-box {
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 999px;
    padding: 7px 14px;
    font-size: 13px;
    color: var(--text);
    width: 185px;
    outline: none;
    transition: border-color 0.2s;
  }
  .search-box:focus { border-color: var(--gold); }
  .density-btn {
    background: var(--surface);
    border: 1px solid var(--border);
    border-radius: 999px;
    padding: 7px 12px;
    font-size: 12px;
    color: var(--muted);
    cursor: pointer;
  }
  .density-btn:hover { border-color: var(--gold); color: var(--text); }

  /* Gallery Grid */
  .grid {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
    gap: 18px;
    padding: 24px 20px;
    max-width: 1420px;
    margin: 0 auto;
  }
  .grid.large {
    grid-template-columns: repeat(auto-fill, minmax(310px, 1fr));
    gap: 22px;
  }
  @media (max-width: 600px) {
    .grid { grid-template-columns: repeat(2, 1fr); gap: 10px; padding: 14px 10px; }
    .grid.large { grid-template-columns: 1fr; }
  }

  .card {
    background: var(--surface);
    border: 1.5px solid var(--border);
    border-radius: 12px;
    overflow: hidden;
    box-shadow: 0 6px 20px rgba(42, 36, 32, 0.04);
    transition: transform 0.2s ease, box-shadow 0.2s ease, border-color 0.2s ease;
    position: relative;
  }
  .card:hover {
    transform: translateY(-2px);
    box-shadow: 0 12px 28px rgba(42, 36, 32, 0.09);
  }
  .card.picked {
    border-color: var(--gold);
    box-shadow: 0 8px 24px rgba(184, 146, 74, 0.22);
    background: #fffdf8;
  }
  .thumb-wrap {
    position: relative;
    aspect-ratio: 3 / 2;
    background: #efeae2;
    cursor: zoom-in;
    overflow: hidden;
  }
  .thumb-wrap img {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
    transition: transform 0.35s ease;
  }
  .card:hover .thumb-wrap img { transform: scale(1.03); }

  .pick-btn {
    position: absolute;
    top: 10px;
    right: 10px;
    width: 38px;
    height: 38px;
    border-radius: 50%;
    border: 1px solid rgba(255,255,255,0.75);
    background: rgba(255, 255, 255, 0.88);
    backdrop-filter: blur(4px);
    color: var(--muted);
    font-size: 18px;
    cursor: pointer;
    display: flex;
    align-items: center;
    justify-content: center;
    box-shadow: 0 3px 10px rgba(0,0,0,0.14);
    transition: all 0.18s ease;
  }
  .pick-btn:hover { transform: scale(1.08); color: var(--rose); }
  .card.picked .pick-btn {
    background: var(--gold);
    color: #ffffff;
    border-color: var(--gold);
  }
  .picked-ribbon {
    display: none;
    position: absolute;
    top: 10px;
    left: 10px;
    background: rgba(184, 146, 74, 0.94);
    color: #fff;
    font-size: 10.5px;
    font-weight: 700;
    letter-spacing: 0.5px;
    padding: 4px 9px;
    border-radius: 999px;
  }
  .card.picked .picked-ribbon { display: inline-block; }

  .card-foot {
    padding: 10px 12px;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
  }
  .fname {
    font-size: 12.5px;
    font-weight: 600;
    color: var(--text);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .note-ind {
    font-size: 11px;
    color: var(--gold-dark);
    background: var(--gold-soft);
    padding: 2px 7px;
    border-radius: 999px;
    white-space: nowrap;
  }

  /* Empty State */
  .empty-state {
    grid-column: 1 / -1;
    text-align: center;
    padding: 56px 20px;
    color: var(--muted);
    font-size: 15px;
  }

  /* Floating Bottom Bar */
  footer {
    position: fixed;
    bottom: 0; left: 0; right: 0;
    z-index: 35;
    background: rgba(255, 253, 249, 0.95);
    backdrop-filter: blur(12px);
    border-top: 1px solid var(--border);
    padding: 12px 20px;
    box-shadow: 0 -6px 24px rgba(42, 36, 32, 0.06);
  }
  .footer-inner {
    max-width: 1420px;
    margin: 0 auto;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 12px;
    flex-wrap: wrap;
  }
  .client-input {
    background: var(--surface);
    border: 1px solid var(--border);
    color: var(--text);
    padding: 9px 14px;
    border-radius: 8px;
    font-size: 13.5px;
    width: 230px;
    outline: none;
  }
  .client-input:focus { border-color: var(--gold); }
  .count-pill {
    font-size: 13.5px;
    font-weight: 600;
    color: var(--gold-dark);
    background: var(--gold-soft);
    padding: 7px 14px;
    border-radius: 999px;
  }
  .btn-submit {
    background: linear-gradient(135deg, #c69f55, #a47e37);
    color: #fff;
    border: none;
    padding: 11px 24px;
    border-radius: 999px;
    font-size: 14px;
    font-weight: 600;
    cursor: pointer;
    box-shadow: 0 4px 14px rgba(184, 146, 74, 0.35);
    transition: transform 0.15s, opacity 0.15s;
  }
  .btn-submit:hover { transform: translateY(-1px); }
  .btn-submit:disabled { opacity: 0.55; cursor: not-allowed; }

  /* Fullscreen Lightbox */
  .modal {
    display: none;
    position: fixed;
    inset: 0;
    z-index: 60;
    background: rgba(18, 16, 14, 0.95);
    flex-direction: column;
    color: #f5f2ed;
  }
  .modal.open { display: flex; }
  .modal-top {
    padding: 14px 20px;
    display: flex;
    justify-content: space-between;
    align-items: center;
    border-bottom: 1px solid rgba(255,255,255,0.08);
  }
  .modal-close {
    background: rgba(255,255,255,0.1);
    color: #fff;
    border: 1px solid rgba(255,255,255,0.2);
    padding: 6px 14px;
    border-radius: 999px;
    font-size: 13px;
    cursor: pointer;
  }
  .modal-body {
    flex: 1;
    display: flex;
    align-items: center;
    justify-content: center;
    position: relative;
    overflow: hidden;
    padding: 14px;
  }
  .modal-body img {
    max-width: 100%;
    max-height: 100%;
    object-fit: contain;
    border-radius: 4px;
  }
  .nav-btn {
    position: absolute;
    top: 50%;
    transform: translateY(-50%);
    background: rgba(255,255,255,0.14);
    color: #fff;
    border: none;
    width: 46px;
    height: 56px;
    font-size: 26px;
    border-radius: 8px;
    cursor: pointer;
    backdrop-filter: blur(4px);
  }
  .nav-btn:hover { background: rgba(184, 146, 74, 0.85); }
  .nav-prev { left: 14px; }
  .nav-next { right: 14px; }
  .modal-bot {
    padding: 14px 20px;
    background: rgba(24, 21, 18, 0.96);
    border-top: 1px solid rgba(255,255,255,0.08);
    display: flex;
    gap: 12px;
    align-items: center;
    justify-content: center;
    flex-wrap: wrap;
  }
  .btn-pick-lg {
    background: rgba(255,255,255,0.12);
    color: #fff;
    border: 1px solid rgba(255,255,255,0.25);
    padding: 10px 20px;
    border-radius: 999px;
    font-size: 14px;
    font-weight: 600;
    cursor: pointer;
  }
  .btn-pick-lg.active {
    background: var(--gold);
    border-color: var(--gold);
    color: #fff;
  }
  .modal-note {
    background: rgba(255,255,255,0.08);
    border: 1px solid rgba(255,255,255,0.18);
    color: #fff;
    padding: 10px 14px;
    border-radius: 999px;
    font-size: 13.5px;
    width: 300px;
    outline: none;
  }
  .modal-note::placeholder { color: #b5aea6; }

  /* Success Popup */
  .toast-overlay {
    display: none;
    position: fixed;
    inset: 0;
    z-index: 80;
    background: rgba(42, 36, 32, 0.55);
    backdrop-filter: blur(4px);
    align-items: center;
    justify-content: center;
    padding: 20px;
  }
  .toast-overlay.open { display: flex; }
  .toast-card {
    background: #fff;
    border: 1px solid var(--border);
    border-radius: 16px;
    padding: 32px 28px;
    max-width: 420px;
    text-align: center;
    box-shadow: 0 20px 50px rgba(0,0,0,0.2);
  }
  .toast-card h3 {
    font-family: 'Cormorant Garamond', Georgia, serif;
    font-size: 28px;
    color: var(--text);
    margin: 8px 0;
  }
  .toast-card p { color: var(--muted); font-size: 14px; line-height: 1.6; margin-bottom: 18px; }
</style>
</head>
<body>

<section class="hero">
  <div class="hero-kicker">Nikon Studio • Wedding Gallery</div>
  <h1><?= $safeTitle ?></h1>
  <div class="hero-ornament">✦</div>
  <p class="hero-sub"><?= htmlspecialchars($expText, ENT_QUOTES, 'UTF-8') ?> &nbsp;•&nbsp; Nhấn vào ảnh để xem rõ nét, nhấn ♥ để chọn ảnh yêu thích</p>
</section>

<div class="toolbar">
  <div class="toolbar-inner">
    <div class="tabs">
      <button class="tab active" id="tabAll" onclick="setTab('all')">Tất cả ảnh (<span id="cntAll">0</span>)</button>
      <button class="tab" id="tabPicked" onclick="setTab('picked')">Đã chọn ♥ (<span id="cntPicked">0</span>)</button>
    </div>
    <div class="controls">
      <input class="search-box" id="searchBox" placeholder="Tìm mã số ảnh..." oninput="renderGrid()"/>
      <button class="density-btn" id="btnDensity" onclick="toggleDensity()">Xem ảnh lớn</button>
    </div>
  </div>
</div>

<div class="grid" id="grid"></div>

<footer>
  <div class="footer-inner">
    <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap;">
      <input class="client-input" id="clientName" placeholder="Tên Cô Dâu / Chú Rể (hoặc Khách)..."/>
      <span class="count-pill" id="footerCount">Đã chọn: 0 ảnh</span>
    </div>
    <button class="btn-submit" id="btnSubmit" onclick="submitPicks()">Gửi Danh Sách Ảnh Đã Chọn</button>
  </div>
</footer>

<div class="modal" id="modal">
  <div class="modal-top">
    <span id="modalTitle" style="font-weight:600;font-size:14px;"></span>
    <button class="modal-close" onclick="closeModal()">Đóng (ESC)</button>
  </div>
  <div class="modal-body" id="modalBody">
    <button class="nav-btn nav-prev" onclick="stepModal(-1)">‹</button>
    <img id="modalImg" src=""/>
    <button class="nav-btn nav-next" onclick="stepModal(1)">›</button>
  </div>
  <div class="modal-bot">
    <button class="btn-pick-lg" id="modalPickBtn" onclick="toggleCurrentModalPick()">♥ Chọn ảnh này</button>
    <input class="modal-note" id="modalNote" placeholder="Ghi chú cho Studio (VD: bóp gọn, chỉnh sáng)..." oninput="saveModalNote()"/>
  </div>
</div>

<div class="toast-overlay" id="successModal">
  <div class="toast-card">
    <div style="font-size:34px;color:var(--gold);">♥</div>
    <h3>Đã gửi danh sách thành công!</h3>
    <p id="successMsg">Studio đã nhận được danh sách ảnh bạn chọn.</p>
    <button class="btn-submit" onclick="document.getElementById('successModal').classList.remove('open')">Đóng lại</button>
  </div>
</div>

<script>
const albumId = <?= json_encode($albumId) ?>;
const rawPhotos = <?= $photosJson ?>;
const photos = rawPhotos.map(p => typeof p === 'string' ? { name: p, drive_id: '' } : { name: p.name || '', drive_id: p.drive_id || '' }).filter(p => p.name);
let picks = JSON.parse(localStorage.getItem('nikon_web_picks_' + albumId) || '{}');
let currentTab = 'all';
let modalIdx = 0;
let touchStartX = 0;

document.getElementById('cntAll').innerText = photos.length;
renderGrid();

function photoUrl(item, size) {
  if (item.drive_id) {
    return 'https://lh3.googleusercontent.com/d/' + encodeURIComponent(item.drive_id) + '=w' + size;
  }
  return 'albums/' + encodeURIComponent(albumId) + '/photos/' + encodeURIComponent(item.name);
}
function fallbackUrl(item, size) {
  if (item.drive_id) {
    return 'https://drive.google.com/thumbnail?id=' + encodeURIComponent(item.drive_id) + '&sz=w' + size;
  }
  return '';
}
function saveState() { localStorage.setItem('nikon_web_picks_' + albumId, JSON.stringify(picks)); }

function setTab(t) {
  currentTab = t;
  document.getElementById('tabAll').classList.toggle('active', t === 'all');
  document.getElementById('tabPicked').classList.toggle('active', t === 'picked');
  renderGrid();
}

function toggleDensity() {
  const g = document.getElementById('grid');
  const isLarge = g.classList.toggle('large');
  document.getElementById('btnDensity').innerText = isLarge ? 'Xem lưới gọn' : 'Xem ảnh lớn';
}

function togglePick(name, ev) {
  if (ev) ev.stopPropagation();
  if (picks[name] !== undefined) delete picks[name];
  else picks[name] = '';
  saveState();
  renderGrid();
}

function getFilteredList() {
  const q = (document.getElementById('searchBox').value || '').trim().toLowerCase();
  return photos.filter(item => {
    if (currentTab === 'picked' && picks[item.name] === undefined) return false;
    if (q && !item.name.toLowerCase().includes(q)) return false;
    return true;
  });
}

function renderGrid() {
  const pickedCount = Object.keys(picks).length;
  document.getElementById('cntPicked').innerText = pickedCount;
  document.getElementById('footerCount').innerText = 'Đã chọn: ' + pickedCount + ' / ' + photos.length + ' ảnh';
  const list = getFilteredList();
  const grid = document.getElementById('grid');

  if (list.length === 0) {
    grid.innerHTML = `<div class="empty-state">${currentTab === 'picked' ? 'Bạn chưa chọn tấm ảnh nào. Hãy nhấn ♥ trên ảnh yêu thích nhé!' : 'Không tìm thấy ảnh phù hợp.'}</div>`;
    return;
  }

  grid.innerHTML = list.map(item => {
    const name = item.name;
    const isPicked = picks[name] !== undefined;
    const hasNote = isPicked && picks[name].trim().length > 0;
    const safeJs = name.replace(/\\/g, '\\\\').replace(/'/g, "\\'");
    const fb = fallbackUrl(item, 600);
    const onErr = fb ? `onerror="if(!this.dataset.fb){this.dataset.fb='1';this.src='${fb}';}"` : '';
    return `<div class="card ${isPicked ? 'picked' : ''}">
      <div class="thumb-wrap" onclick="openModal('${safeJs}')">
        <img loading="lazy" src="${photoUrl(item, 600)}" ${onErr} alt="${name}"/>
        <span class="picked-ribbon">ĐÃ CHỌN</span>
        <button class="pick-btn" onclick="togglePick('${safeJs}', event)" title="Chọn / Bỏ chọn">${isPicked ? '♥' : '♡'}</button>
      </div>
      <div class="card-foot">
        <span class="fname" title="${name}">${name}</span>
        ${hasNote ? '<span class="note-ind">✎ Ghi chú</span>' : ''}
      </div>
    </div>`;
  }).join('');
}

function openModal(name) {
  const list = getFilteredList();
  modalIdx = Math.max(0, list.findIndex(item => item.name === name));
  document.getElementById('modal').classList.add('open');
  updateModal(list);
}
function closeModal() { document.getElementById('modal').classList.remove('open'); }
function stepModal(dir) {
  const list = getFilteredList();
  if (list.length === 0) return;
  modalIdx = (modalIdx + dir + list.length) % list.length;
  updateModal(list);
}
function updateModal(list) {
  const item = list[modalIdx];
  if (!item) return;
  const name = item.name;
  document.getElementById('modalTitle').innerText = name + '  •  Ảnh ' + (modalIdx + 1) + ' / ' + list.length;
  const modalImg = document.getElementById('modalImg');
  modalImg.dataset.fb = '';
  const fb = fallbackUrl(item, 1800);
  modalImg.onerror = fb ? function() { if (!this.dataset.fb) { this.dataset.fb = '1'; this.src = fb; } } : null;
  modalImg.src = photoUrl(item, 1800);

  const isPicked = picks[name] !== undefined;
  const btn = document.getElementById('modalPickBtn');
  btn.classList.toggle('active', isPicked);
  btn.innerText = isPicked ? '♥ Đã chọn (Nhấn để bỏ)' : '♡ Chọn ảnh này';
  const noteEl = document.getElementById('modalNote');
  noteEl.value = isPicked ? picks[name] : '';
  noteEl.dataset.name = name;
}
function toggleCurrentModalPick() {
  const list = getFilteredList();
  const item = list[modalIdx];
  if (!item) return;
  togglePick(item.name);
  updateModal(list);
}
function saveModalNote() {
  const noteEl = document.getElementById('modalNote');
  const name = noteEl.dataset.name;
  if (!name) return;
  if (picks[name] === undefined) picks[name] = '';
  picks[name] = noteEl.value;
  saveState();
  renderGrid();
}

// Keyboard + Mobile Touch Swipe in Lightbox
document.addEventListener('keydown', e => {
  if (!document.getElementById('modal').classList.contains('open')) return;
  if (e.key === 'Escape') closeModal();
  if (e.key === 'ArrowLeft') stepModal(-1);
  if (e.key === 'ArrowRight') stepModal(1);
});
const mb = document.getElementById('modalBody');
mb.addEventListener('touchstart', e => { touchStartX = e.changedTouches[0].screenX; }, { passive: true });
mb.addEventListener('touchend', e => {
  const dx = e.changedTouches[0].screenX - touchStartX;
  if (Math.abs(dx) > 45) stepModal(dx < 0 ? 1 : -1);
}, { passive: true });

async function submitPicks() {
  const names = Object.keys(picks);
  if (names.length === 0) { alert('Bạn chưa chọn ảnh nào!'); return; }
  const clientName = document.getElementById('clientName').value.trim() || 'Khách hàng';
  const btn = document.getElementById('btnSubmit');
  btn.disabled = true; btn.innerText = 'Đang gửi...';
  try {
    const res = await fetch('?api=submit&id=' + encodeURIComponent(albumId), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ clientName, picks: names.map(n => ({ name: n, note: picks[n] || '' })) })
    });
    const data = await res.json();
    if (data.ok) {
      document.getElementById('successMsg').innerText = 'Cảm ơn ' + clientName + '! Studio đã nhận được ' + data.count + ' ảnh bạn chọn kèm ghi chú.';
      document.getElementById('successModal').classList.add('open');
    } else {
      alert(data.error || 'Không gửi được!');
    }
  } catch (err) {
    alert('Không gửi được, vui lòng thử lại hoặc báo cho Studio.');
  } finally {
    btn.disabled = false; btn.innerText = 'Gửi Danh Sách Ảnh Đã Chọn';
  }
}
</script>
</body>
</html>
<?php
}

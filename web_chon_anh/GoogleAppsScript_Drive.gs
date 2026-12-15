/**
 * NIKON STUDIO TOOL v4.0 - GOOGLE DRIVE UPLOADER (APPS SCRIPT WEB APP)
 * Hướng dẫn cài đặt (30 giây):
 * 1. Truy cập https://script.google.com/ -> Bấm "Dự án mới" (New Project)
 * 2. Xóa hết code mẫu, dán toàn bộ code này vào và bấm Lưu (Ctrl+S)
 * 3. Bấm "Triển khai" (Deploy) -> "Tạo lượt triển khai mới" (New deployment)
 *    - Chọn loại: "Ứng dụng web" (Web app)
 *    - Thực thi dưới tư cách (Execute as): "Tôi" (Me)
 *    - Ai có quyền truy cập (Who has access): "Bất kỳ ai" (Anyone)
 * 4. Bấm Triển khai -> Cấp quyền Google Drive -> Copy đường dẫn Web App (https://script.google.com/macros/s/.../exec)
 * 5. Dán đường dẫn đó vào ô "Google Apps Script URL" trong phần mềm Nikon Studio Tool!
 */

var ROOT_FOLDER_NAME = 'NikonStudio_ChonAnh_Web';

function doGet(e) {
  return jsonOut({ ok: true, app: 'NikonStudioDriveUploader', version: '4.0' });
}

function doPost(e) {
  try {
    var body = JSON.parse(e.postData.contents || '{}');
    var action = body.action || '';

    if (action === 'create_folder') {
      var root = getOrCreateRootFolder();
      var title = (body.title || 'Album_Studio').replace(/[\\/:*?"<>|]/g, '_');
      var stamp = Utilities.formatDate(new Date(), 'GMT+7', 'yyyyMMdd_HHmm');
      var folder = root.createFolder(title + '_' + stamp);
      folder.setSharing(DriveApp.Access.ANYONE_WITH_LINK, DriveApp.Permission.VIEW);
      return jsonOut({ ok: true, folderId: folder.getId(), folderName: folder.getName() });
    }

    if (action === 'upload_photo') {
      var folderId = body.folderId || '';
      var fileName = body.fileName || 'photo.jpg';
      var base64Data = body.base64Data || '';
      if (!folderId || !base64Data) {
        return jsonOut({ ok: false, error: 'Missing folderId or base64Data' });
      }

      var folder = DriveApp.getFolderById(folderId);
      var bytes = Utilities.base64Decode(base64Data);
      var blob = Utilities.newBlob(bytes, 'image/jpeg', fileName);
      var file = folder.createFile(blob);
      file.setSharing(DriveApp.Access.ANYONE_WITH_LINK, DriveApp.Permission.VIEW);

      return jsonOut({ ok: true, fileId: file.getId(), name: fileName });
    }

    if (action === 'delete_folder') {
      var delId = body.folderId || '';
      if (delId) {
        var f = DriveApp.getFolderById(delId);
        f.setTrashed(true);
      }
      return jsonOut({ ok: true, deleted: true });
    }

    return jsonOut({ ok: false, error: 'Unknown action: ' + action });
  } catch (err) {
    return jsonOut({ ok: false, error: err.toString() });
  }
}

function getOrCreateRootFolder() {
  var iter = DriveApp.getFoldersByName(ROOT_FOLDER_NAME);
  if (iter.hasNext()) return iter.next();
  return DriveApp.createFolder(ROOT_FOLDER_NAME);
}

function jsonOut(obj) {
  return ContentService
    .createTextOutput(JSON.stringify(obj))
    .setMimeType(ContentService.MimeType.JSON);
}

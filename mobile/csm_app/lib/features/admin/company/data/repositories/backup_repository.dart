import 'dart:io';

import '../../../../../core/network/api_client.dart';
import '../models/backup_summary.dart';

class BackupRepository {
  BackupRepository(this._apiClient);

  final ApiClient _apiClient;

  Future<File> createBackup() async {
    return _apiClient.postToTempFile('/backup/create');
  }

  Future<void> restoreBackup(File file) async {
    await _apiClient.postMultipart(
      endpoint: '/backup/restore',
      file: file,
      fieldName: 'backupFile',
    );
  }

  Future<BackupSummary> getSummary() async {
    final json = await _apiClient.get('/dashboard/statistics');

    return BackupSummary.fromJson(json);
  }
}

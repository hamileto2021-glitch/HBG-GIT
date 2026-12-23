import 'dart:io';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';

import '../data/repositories/backup_repository.dart';

class BackupScreen extends StatefulWidget {
  const BackupScreen({
    super.key,
    required this.repository,
  });

  final BackupRepository repository;

  @override
  State<BackupScreen> createState() => _BackupScreenState();
}

class _BackupScreenState extends State<BackupScreen> {
  bool _creating = false;
  bool _restoring = false;

  bool get _busy => _creating || _restoring;

  Future<void> _createBackup() async {
    setState(() => _creating = true);

    try {
      final bytes = await widget.repository.createBackup();

      if (!mounted) return;

      final now = DateTime.now();
      final fileName =
          'CSM_${now.year.toString().padLeft(4, '0')}'
          '${now.month.toString().padLeft(2, '0')}'
          '${now.day.toString().padLeft(2, '0')}_'
          '${now.hour.toString().padLeft(2, '0')}'
          '${now.minute.toString().padLeft(2, '0')}'
          '${now.second.toString().padLeft(2, '0')}.dump';

      final savedPath = await FilePicker.platform.saveFile(
        dialogTitle: 'Save database backup',
        fileName: fileName,
        type: FileType.custom,
        allowedExtensions: ['dump'],
        bytes: bytes,
      );

      if (!mounted) return;

      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(
          content: Text(
            savedPath == null
                ? 'Backup downloaded. Save location was not selected.'
                : 'Backup saved successfully.',
          ),
        ),
      );
    } catch (e) {
      if (!mounted) return;

      _showMessage('Backup failed: $e');
    } finally {
      if (mounted) {
        setState(() => _creating = false);
      }
    }
  }

  Future<void> _restoreBackup() async {
    try {
      final result = await FilePicker.platform.pickFiles(
        dialogTitle: 'Select PostgreSQL backup',
        type: FileType.custom,
        allowedExtensions: ['dump'],
        allowMultiple: false,
        withData: false,
      );

      if (!mounted || result == null || result.files.isEmpty) {
        return;
      }

      final selected = result.files.single;
      final filePath = selected.path;

      if (filePath == null || filePath.isEmpty) {
        _showMessage('Unable to access the selected backup file.');
        return;
      }

      final file = File(filePath);

      if (!await file.exists()) {
        _showMessage('The selected backup file could not be found.');
        return;
      }

      final fileSize = await file.length();

      if (fileSize == 0 || fileSize > 1024 * 1024 * 1024) {
        _showMessage('Select a non-empty backup file no larger than 1 GB.');
        return;
      }

      if (!mounted) return;

      final confirmed = await showDialog<bool>(
        context: context,
        barrierDismissible: false,
        builder: (dialogContext) => AlertDialog(
          title: const Text('Confirm database restore'),
          content: Text(
            'You are about to restore "${selected.name}".\n\n'
            'This operation can replace existing database objects '
            'and affect current application data. It cannot be '
            'automatically undone.\n\n'
            'Only continue if this is the correct backup and you '
            'have secured any data you need to keep.',
          ),
          actions: [
            TextButton(
              onPressed: () =>
                  Navigator.of(dialogContext).pop(false),
              child: const Text('Cancel'),
            ),
            FilledButton(
              style: FilledButton.styleFrom(
                backgroundColor: Theme.of(context).colorScheme.error,
              ),
              onPressed: () =>
                  Navigator.of(dialogContext).pop(true),
              child: const Text('Restore database'),
            ),
          ],
        ),
      );

      if (!mounted || confirmed != true) return;

      setState(() => _restoring = true);

      await widget.repository.restoreBackup(file);

      if (!mounted) return;

      _showMessage('Database restore completed successfully.');
    } catch (e) {
      if (!mounted) return;

      _showMessage('Restore failed: $e');
    } finally {
      if (mounted) {
        setState(() => _restoring = false);
      }
    }
  }

  void _showMessage(String message) {
    ScaffoldMessenger.of(context).showSnackBar(
      SnackBar(content: Text(message)),
    );
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(
        title: const Text('Database Backup'),
      ),
      body: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          Card(
            child: Padding(
              padding: const EdgeInsets.all(20),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  const Icon(
                    Icons.backup,
                    size: 40,
                  ),
                  const SizedBox(height: 16),
                  Text(
                    'Create database backup',
                    style: Theme.of(context).textTheme.titleLarge,
                  ),
                  const SizedBox(height: 8),
                  const Text(
                    'Generate a PostgreSQL backup archive and save '
                    'the .dump file to your device. Keep the file in '
                    'a secure location.',
                  ),
                  const SizedBox(height: 20),
                  SizedBox(
                    width: double.infinity,
                    child: FilledButton.icon(
                      onPressed: _busy ? null : _createBackup,
                      icon: _creating
                          ? const SizedBox(
                              width: 18,
                              height: 18,
                              child: CircularProgressIndicator(
                                strokeWidth: 2,
                              ),
                            )
                          : const Icon(Icons.download),
                      label: Text(
                        _creating
                            ? 'Creating backup...'
                            : 'Download backup',
                      ),
                    ),
                  ),
                ],
              ),
            ),
          ),
          const SizedBox(height: 16),
          Card(
            child: Padding(
              padding: const EdgeInsets.all(20),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  const Icon(
                    Icons.restore,
                    size: 40,
                  ),
                  const SizedBox(height: 16),
                  Text(
                    'Restore database',
                    style: Theme.of(context).textTheme.titleLarge,
                  ),
                  const SizedBox(height: 8),
                  const Text(
                    'Select a PostgreSQL custom-format .dump file '
                    'stored on this device. Restoring can replace '
                    'existing database objects.',
                  ),
                  const SizedBox(height: 20),
                  SizedBox(
                    width: double.infinity,
                    child: OutlinedButton.icon(
                      onPressed: _busy ? null : _restoreBackup,
                      icon: _restoring
                          ? const SizedBox(
                              width: 18,
                              height: 18,
                              child: CircularProgressIndicator(
                                strokeWidth: 2,
                              ),
                            )
                          : const Icon(Icons.upload_file),
                      label: Text(
                        _restoring
                            ? 'Restoring database...'
                            : 'Select backup and restore',
                      ),
                    ),
                  ),
                ],
              ),
            ),
          ),
          const SizedBox(height: 16),
          Text(
            'Backup files are downloaded to your device. '
            'The server does not retain a backup catalogue.',
            style: Theme.of(context).textTheme.bodySmall,
          ),
        ],
      ),
    );
  }
}

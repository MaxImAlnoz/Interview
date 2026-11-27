import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;

import 'admin_login_page.dart';

class AdminPage extends StatefulWidget {
  const AdminPage({required this.token, super.key});

  final String token;

  @override
  State<AdminPage> createState() => _AdminPageState();
}

class _AdminPageState extends State<AdminPage> {
  static const _titles = [
    'Профили',
    'Компетенции',
    'Критерии',
    'Учетные записи',
    'Модерация интервью',
  ];
  final _storage = const FlutterSecureStorage();
  int _tab = 0;
  bool _loading = false;
  String? _error;
  List<Map<String, dynamic>> _profiles = [];
  List<Map<String, dynamic>> _competencies = [];
  List<Map<String, dynamic>> _criteria = [];
  List<Map<String, dynamic>> _users = [];
  List<Map<String, dynamic>> _moderation = [];
  Map<String, dynamic>? _me;

  Set<String> get _roles => (_me?['roles'] as List? ?? const [])
      .whereType<String>()
      .toSet();
  bool get _isAdmin => _roles.contains('admin');
  bool get _canEditCatalog =>
      _isAdmin || _roles.contains('catalog_editor');
  bool get _canReviewCriteria =>
      _canEditCatalog || _roles.contains('expert_reviewer');
  List<int> get _availableTabs => _me == null
      ? [0, 1, 2, 3]
      : [
          if (_canEditCatalog) 0,
          if (_canEditCatalog) 1,
          if (_canReviewCriteria) 2,
          if (_isAdmin) 3,
          if (_isAdmin || _roles.contains('expert_reviewer')) 4,
        ];

  Uri _uri(String path) => Uri.parse('$adminApiBase/api/v1$path');
  Map<String, String> get _headers => {
    'Authorization': 'Bearer ${widget.token}',
    'Content-Type': 'application/json',
  };

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<dynamic> _request(String method, String path, [Object? body]) async {
    final uri = _uri(path);
    final pendingResponse = switch (method) {
      'GET' => http.get(uri, headers: _headers),
      'POST' => http.post(uri, headers: _headers, body: jsonEncode(body)),
      'PUT' => http.put(uri, headers: _headers, body: jsonEncode(body)),
      'DELETE' => http.delete(uri, headers: _headers),
      _ => throw ArgumentError.value(method, 'method'),
    };
    final response = await pendingResponse.timeout(const Duration(seconds: 30));
    if (response.statusCode == 204 || response.body.isEmpty) return null;
    dynamic decoded;
    try {
      decoded = jsonDecode(response.body);
    } on FormatException {
      decoded = null;
    }
    if (response.statusCode < 200 || response.statusCode >= 300) {
      final detail = decoded is Map ? decoded['detail'] : null;
      throw StateError(
        detail is String ? detail : 'Ошибка API (${response.statusCode}).',
      );
    }
    return decoded;
  }

  List<Map<String, dynamic>> _maps(dynamic value) => value is List
      ? value.whereType<Map>().map(Map<String, dynamic>.from).toList()
      : <Map<String, dynamic>>[];

  Future<void> _load() async {
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final me = Map<String, dynamic>.from(
        await _request('GET', '/auth/me') as Map,
      );
      final roles = (me['roles'] as List? ?? const []).whereType<String>().toSet();
      final canEditCatalog =
          roles.contains('admin') || roles.contains('catalog_editor');
      final canReviewCriteria =
          canEditCatalog || roles.contains('expert_reviewer');
      final isAdmin = roles.contains('admin');
      final profiles = canEditCatalog
          ? _maps(await _request('GET', '/admin/profiles'))
          : <Map<String, dynamic>>[];
      final competencies = canEditCatalog
          ? _maps(await _request('GET', '/admin/competencies'))
          : <Map<String, dynamic>>[];
      final criteria = canReviewCriteria
          ? _maps(await _request('GET', '/admin/criteria'))
          : <Map<String, dynamic>>[];
      final users = _tab == 3 && isAdmin
          ? _maps(await _request('GET', '/admin/users'))
          : <Map<String, dynamic>>[];
      final moderation = _tab == 4 &&
              (isAdmin || roles.contains('expert_reviewer'))
          ? _maps(await _request('GET', '/admin/moderation/interviews'))
          : <Map<String, dynamic>>[];
      if (!mounted) return;
      setState(() {
        _me = me;
        if (_availableTabs.isNotEmpty && !_availableTabs.contains(_tab)) {
          _tab = _availableTabs.first;
        }
        _profiles = profiles;
        _competencies = competencies;
        _criteria = criteria;
        _users = users;
        _moderation = moderation;
      });
    } catch (error) {
      if (mounted) {
        setState(
          () => _error = error.toString().replaceFirst('Bad state: ', ''),
        );
      }
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  Future<void> _logout() async {
    try {
      await _request('POST', '/auth/logout', {});
    } catch (_) {
      // Delete the local bearer even if the API is offline; it cannot be reused here.
    }
    await _storage.delete(key: adminTokenStorageKey);
    if (mounted) Navigator.of(context).pop();
  }

  Future<void> _save(
    String path,
    Map<String, dynamic> body, {
    String method = 'POST',
  }) async {
    await _request(method, path, body);
    await _load();
  }

  Future<void> _createDialog() async {
    switch (_tab) {
      case 0:
        await _profileDialog();
      case 1:
        await _competencyDialog();
      case 2:
        await _criterionDialog();
      case 3:
        await _userDialog();
    }
  }

  Future<void> _profileDialog([Map<String, dynamic>? current]) async {
    final name = TextEditingController(text: current?['name'] as String? ?? '');
    final role = TextEditingController(
      text: current?['role'] as String? ?? 'Backend Engineer',
    );
    final technologies = TextEditingController(
      text: ((current?['technologies'] as List?) ?? const []).join(', '),
    );
    var level = current?['targetLevel'] as String? ?? 'Middle';
    final formKey = GlobalKey<FormState>();
    final saved = await showDialog<bool>(
      context: context,
      builder: (dialogContext) => StatefulBuilder(
        builder: (context, refresh) => AlertDialog(
          title: Text(current == null ? 'Новый профиль' : 'Изменить профиль'),
          content: SizedBox(
            width: 460,
            child: Form(
              key: formKey,
              child: SingleChildScrollView(
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    _field(name, 'Название профиля'),
                    const SizedBox(height: 12),
                    _field(role, 'Роль (например, Backend Engineer)'),
                    const SizedBox(height: 12),
                    DropdownButtonFormField<String>(
                      initialValue: level,
                      decoration: const InputDecoration(
                        labelText: 'Уровень',
                        border: OutlineInputBorder(),
                      ),
                      items: const ['Junior', 'Middle', 'Senior']
                          .map(
                            (x) => DropdownMenuItem(value: x, child: Text(x)),
                          )
                          .toList(),
                      onChanged: (value) =>
                          refresh(() => level = value ?? level),
                    ),
                    const SizedBox(height: 12),
                    _field(technologies, 'Технологии через запятую'),
                  ],
                ),
              ),
            ),
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(dialogContext, false),
              child: const Text('Отмена'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(
                dialogContext,
                formKey.currentState!.validate(),
              ),
              child: const Text('Сохранить'),
            ),
          ],
        ),
      ),
    );
    if (saved == true) {
      try {
        final body = {
          'name': name.text.trim(),
          'role': role.text.trim(),
          'targetLevel': level,
          'technologies': _csv(technologies.text),
        };
        await _save(
          current == null
              ? '/admin/profiles'
              : '/admin/profiles/${current['id']}',
          body,
          method: current == null ? 'POST' : 'PUT',
        );
      } catch (error) {
        _showError(error);
      }
    }
    name.dispose();
    role.dispose();
    technologies.dispose();
  }

  Future<void> _competencyDialog() async {
    final code = TextEditingController();
    final name = TextEditingController();
    var critical = false;
    final formKey = GlobalKey<FormState>();
    final saved = await showDialog<bool>(
      context: context,
      builder: (dialogContext) => StatefulBuilder(
        builder: (context, refresh) => AlertDialog(
          title: const Text('Новая компетенция'),
          content: SizedBox(
            width: 460,
            child: Form(
              key: formKey,
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  _field(code, 'Системный код'),
                  const SizedBox(height: 12),
                  _field(name, 'Название'),
                  CheckboxListTile(
                    value: critical,
                    title: const Text('Критичная'),
                    onChanged: (v) => refresh(() => critical = v ?? false),
                  ),
                ],
              ),
            ),
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(dialogContext, false),
              child: const Text('Отмена'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(
                dialogContext,
                formKey.currentState!.validate(),
              ),
              child: const Text('Сохранить'),
            ),
          ],
        ),
      ),
    );
    if (saved == true) {
      try {
        await _save('/admin/competencies', {
          'code': code.text.trim(),
          'name': name.text.trim(),
          'isCritical': critical,
        });
      } catch (error) {
        _showError(error);
      }
    }
    code.dispose();
    name.dispose();
  }

  Future<void> _criterionDialog() async {
    if (_competencies.isEmpty) {
      _showError(StateError('Сначала добавьте компетенцию.'));
      return;
    }
    final statement = TextEditingController();
    final fallback = TextEditingController();
    final roles = TextEditingController(text: 'backend engineer');
    final technologies = TextEditingController(text: 'C#, .NET, PostgreSQL');
    final weight = TextEditingController(text: '1');
    var competencyId = _competencies.first['id'] as String;
    var level = 'Middle';
    var dimension = 'P';
    var critical = false;
    final formKey = GlobalKey<FormState>();
    final saved = await showDialog<bool>(
      context: context,
      builder: (dialogContext) => StatefulBuilder(
        builder: (context, refresh) => AlertDialog(
          title: const Text('Новый критерий'),
          content: SizedBox(
            width: 520,
            child: Form(
              key: formKey,
              child: SingleChildScrollView(
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    DropdownButtonFormField<String>(
                      initialValue: competencyId,
                      decoration: const InputDecoration(
                        labelText: 'Компетенция',
                        border: OutlineInputBorder(),
                      ),
                      items: _competencies
                          .map(
                            (x) => DropdownMenuItem(
                              value: x['id'] as String,
                              child: Text(
                                x['name'] as String,
                                overflow: TextOverflow.ellipsis,
                              ),
                            ),
                          )
                          .toList(),
                      onChanged: (v) =>
                          refresh(() => competencyId = v ?? competencyId),
                    ),
                    const SizedBox(height: 12),
                    DropdownButtonFormField<String>(
                      initialValue: level,
                      decoration: const InputDecoration(
                        labelText: 'Уровень',
                        border: OutlineInputBorder(),
                      ),
                      items: const ['Junior', 'Middle', 'Senior']
                          .map(
                            (x) => DropdownMenuItem(value: x, child: Text(x)),
                          )
                          .toList(),
                      onChanged: (v) => refresh(() => level = v ?? level),
                    ),
                    const SizedBox(height: 12),
                    DropdownButtonFormField<String>(
                      initialValue: dimension,
                      decoration: const InputDecoration(
                        labelText: 'Измерение',
                        border: OutlineInputBorder(),
                      ),
                      items: const ['K', 'P', 'E', 'A']
                          .map(
                            (x) => DropdownMenuItem(value: x, child: Text(x)),
                          )
                          .toList(),
                      onChanged: (v) =>
                          refresh(() => dimension = v ?? dimension),
                    ),
                    const SizedBox(height: 12),
                    _field(statement, 'Проверяемый критерий', maxLines: 3),
                    const SizedBox(height: 12),
                    _field(
                      fallback,
                      'Резервный вопрос',
                      required: false,
                      maxLines: 2,
                    ),
                    const SizedBox(height: 12),
                    _field(
                      weight,
                      'Вес (число больше 0)',
                      keyboard: TextInputType.number,
                    ),
                    const SizedBox(height: 12),
                    _field(roles, 'Роли-теги через запятую', required: false),
                    const SizedBox(height: 12),
                    _field(
                      technologies,
                      'Технологии через запятую',
                      required: false,
                    ),
                    CheckboxListTile(
                      value: critical,
                      title: const Text('Критичный критерий'),
                      onChanged: (v) => refresh(() => critical = v ?? false),
                    ),
                    const Text(
                      'Новый критерий сохраняется как черновик до проверки.',
                    ),
                  ],
                ),
              ),
            ),
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(dialogContext, false),
              child: const Text('Отмена'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(
                dialogContext,
                formKey.currentState!.validate(),
              ),
              child: const Text('Создать черновик'),
            ),
          ],
        ),
      ),
    );
    if (saved == true) {
      try {
        await _save('/admin/criteria', {
          'competencyId': competencyId,
          'level': level,
          'dimension': dimension,
          'statement': statement.text.trim(),
          'weight': double.tryParse(weight.text) ?? 1,
          'isCritical': critical,
          'fallbackQuestion': fallback.text.trim().isEmpty
              ? null
              : fallback.text.trim(),
          'roles': _csv(roles.text),
          'technologies': _csv(technologies.text),
        });
      } catch (error) {
        _showError(error);
      }
    }
    statement.dispose();
    fallback.dispose();
    roles.dispose();
    technologies.dispose();
    weight.dispose();
  }

  Future<void> _userDialog() async {
    final email = TextEditingController();
    final name = TextEditingController();
    final password = TextEditingController();
    final roles = <String>{'catalog_editor'};
    final saved = await showDialog<bool>(
      context: context,
      builder: (dialogContext) => StatefulBuilder(
        builder: (context, refresh) => AlertDialog(
          title: const Text('Новая учетная запись'),
          content: SizedBox(
            width: 460,
            child: SingleChildScrollView(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  _field(email, 'Email', keyboard: TextInputType.emailAddress),
                  const SizedBox(height: 12),
                  _field(name, 'Имя'),
                  const SizedBox(height: 12),
                  _field(password, 'Временный пароль (не менее 12 символов)'),
                  const SizedBox(height: 8),
                  for (final role in [
                    'admin',
                    'catalog_editor',
                    'expert_reviewer',
                  ])
                    CheckboxListTile(
                      value: roles.contains(role),
                      title: Text(_roleName(role)),
                      onChanged: (v) => refresh(() {
                        if (v == true) {
                          roles.add(role);
                        } else {
                          roles.remove(role);
                        }
                      }),
                    ),
                ],
              ),
            ),
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(dialogContext, false),
              child: const Text('Отмена'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(dialogContext, true),
              child: const Text('Создать'),
            ),
          ],
        ),
      ),
    );
    if (saved == true) {
      try {
        await _save('/admin/users', {
          'email': email.text.trim(),
          'displayName': name.text.trim(),
          'password': password.text,
          'roles': roles.toList(),
        });
      } catch (error) {
        _showError(error);
      }
    }
    email.dispose();
    name.dispose();
    password.dispose();
  }

  Widget _field(
    TextEditingController controller,
    String label, {
    bool required = true,
    int maxLines = 1,
    TextInputType? keyboard,
  }) => TextFormField(
    controller: controller,
    maxLines: maxLines,
    keyboardType: keyboard,
    validator: required
        ? (value) =>
              value == null || value.trim().isEmpty ? 'Заполните поле' : null
        : null,
    decoration: InputDecoration(
      labelText: label,
      border: const OutlineInputBorder(),
    ),
  );

  List<String> _csv(String value) => value
      .split(',')
      .map((x) => x.trim())
      .where((x) => x.isNotEmpty)
      .toSet()
      .toList();
  String _roleName(String role) => switch (role) {
    'admin' => 'Администратор',
    'catalog_editor' => 'Редактор каталога',
    _ => 'Эксперт проверяющий',
  };

  void _showError(Object error) {
    if (!mounted) return;
    ScaffoldMessenger.of(context).showSnackBar(
      SnackBar(content: Text(error.toString().replaceFirst('Bad state: ', ''))),
    );
  }

  Future<void> _deleteProfile(Map<String, dynamic> profile) async {
    try {
      await _request('DELETE', '/admin/profiles/${profile['id']}');
      await _load();
    } catch (error) {
      _showError(error);
    }
  }

  Future<void> _review(Map<String, dynamic> criterion) async {
    final comment = TextEditingController();
    try {
      final decision = await showDialog<Map<String, String>>(
        context: context,
        builder: (dialogContext) => AlertDialog(
          title: const Text('Проверка критерия'),
          content: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text('${criterion['statement'] ?? ''}'),
              const SizedBox(height: 16),
              TextField(
                controller: comment,
                maxLines: 3,
                decoration: const InputDecoration(
                  labelText: 'Комментарий',
                  border: OutlineInputBorder(),
                ),
              ),
            ],
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(dialogContext),
              child: const Text('Отмена'),
            ),
            TextButton(
              onPressed: () => Navigator.pop(dialogContext, {
                'verdict': 'request_changes',
                'comment': comment.text.trim(),
              }),
              child: const Text('На доработку'),
            ),
            FilledButton(
              onPressed: () => Navigator.pop(dialogContext, {
                'verdict': 'approve',
                'comment': comment.text.trim(),
              }),
              child: const Text('Одобрить'),
            ),
          ],
        ),
      );
      if (decision == null) return;
      await _save('/admin/criteria/${criterion['id']}/review', {
        ...decision,
      });
    } catch (error) {
      _showError(error);
    } finally {
      comment.dispose();
    }
  }

  String _interviewStatus(String status) => switch (status) {
    'completed' => 'Завершено',
    'active' => 'В процессе',
    'finishing' => 'Формируется отчёт',
    'failed' => 'Ошибка',
    _ => status,
  };

  Future<void> _showUserStats(Map<String, dynamic> user) async {
    try {
      final stats = Map<String, dynamic>.from(
        await _request('GET', '/admin/users/${user['id']}/stats') as Map,
      );
      if (!mounted) return;
      final counts = Map<String, dynamic>.from(stats['interviews'] as Map);
      final subscription = Map<String, dynamic>.from(
        stats['subscription'] as Map,
      );
      final history = _maps(stats['recentInterviews']);
      await showDialog<void>(
        context: context,
        builder: (dialogContext) => AlertDialog(
          title: Text('Статистика: ${user['displayName']}'),
          content: SizedBox(
            width: double.maxFinite,
            child: SingleChildScrollView(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                mainAxisSize: MainAxisSize.min,
                children: [
                  Text('${user['email']}'),
                  const SizedBox(height: 12),
                  Text(
                    'Интервью: ${counts['total']} всего, '
                    '${counts['completed']} завершено, '
                    '${counts['active']} в процессе, ${counts['failed']} с ошибкой.',
                  ),
                  const SizedBox(height: 8),
                  Text(
                    subscription['planName'] == null
                        ? 'Подписка: нет активного тарифа'
                        : 'Подписка: ${subscription['planName']}. '
                              'Использовано ${subscription['monthlyUsed']} '
                              'из ${subscription['monthlyLimit']} за месяц.',
                  ),
                  const SizedBox(height: 16),
                  Text('Последние интервью',
                      style: Theme.of(context).textTheme.titleSmall),
                  if (history.isEmpty)
                    const Padding(
                      padding: EdgeInsets.only(top: 8),
                      child: Text('У пользователя пока нет интервью.'),
                    ),
                  ...history.map((interview) {
                    final date = DateTime.tryParse(
                      '${interview['createdAt'] ?? ''}',
                    )?.toLocal();
                    final dateText = date == null
                        ? ''
                        : '${date.year.toString().padLeft(4, '0')}-'
                              '${date.month.toString().padLeft(2, '0')}-'
                              '${date.day.toString().padLeft(2, '0')} '
                              '${date.hour.toString().padLeft(2, '0')}:'
                              '${date.minute.toString().padLeft(2, '0')}';
                    final status = _interviewStatus(
                      '${interview['status']}',
                    );
                    return ListTile(
                      contentPadding: EdgeInsets.zero,
                      dense: true,
                      title: Text(
                        '${interview['role'] ?? 'Интервью'} · '
                        '${interview['targetLevel'] ?? ''}',
                      ),
                      subtitle: Text(
                        '$dateText · $status · '
                        '${interview['mode']} · ${interview['language']}',
                      ),
                    );
                  }),
                ],
              ),
            ),
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(dialogContext),
              child: const Text('Закрыть'),
            ),
          ],
        ),
      );
    } catch (error) {
      _showError(error);
    }
  }

  Future<void> _moderateInterview(Map<String, dynamic> interview) async {
    final comment = TextEditingController();
    try {
      final result = await showDialog<Map<String, String>>(
        context: context,
        builder: (dialogContext) => AlertDialog(
          title: const Text('Проверка интервью'),
          content: SizedBox(
            width: double.maxFinite,
            child: SingleChildScrollView(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                mainAxisSize: MainAxisSize.min,
                children: [
                  for (final turn in (interview['turns'] as List? ?? const []).whereType<Map>()) ...[
                    Text('Вопрос ${turn['seq'] ?? ''}', style: Theme.of(context).textTheme.labelLarge),
                    Text('${turn['question'] ?? '—'}'),
                    const SizedBox(height: 6),
                    Text('Ответ: ${turn['answer'] ?? 'нет ответа'}'),
                    const Divider(height: 20),
                  ],
                  TextField(controller: comment, maxLines: 3, maxLength: 2000, decoration: const InputDecoration(labelText: 'Комментарий эксперта')),
                ],
              ),
            ),
          ),
          actions: [
            TextButton(onPressed: () => Navigator.pop(dialogContext), child: const Text('Отмена')),
            TextButton(onPressed: () => Navigator.pop(dialogContext, {'verdict':'request_changes','comment':comment.text.trim()}), child: const Text('Есть замечания')),
            FilledButton(onPressed: () => Navigator.pop(dialogContext, {'verdict':'approve','comment':comment.text.trim()}), child: const Text('Одобрить')),
          ],
        ),
      );
      if (result == null) return;
      await _request('POST', '/admin/moderation/interviews/${interview['id']}', result);
      await _load();
    } catch (error) {
      _showError(error);
    } finally {
      comment.dispose();
    }
  }

  List<Widget> _items() => switch (_tab) {
    0 =>
      _profiles
          .map(
            (item) => Card(
              child: ListTile(
                leading: const CircleAvatar(child: Icon(Icons.badge_outlined)),
                title: Text(
                  '${item['name']}',
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                ),
                subtitle: Text(
                  '${item['role']} · ${item['targetLevel']}\n${(item['technologies'] as List? ?? []).join(', ')}',
                  maxLines: 3,
                  overflow: TextOverflow.ellipsis,
                ),
                isThreeLine: true,
                trailing: PopupMenuButton<String>(
                  onSelected: (v) {
                    if (v == 'edit') _profileDialog(item);
                    if (v == 'delete') _deleteProfile(item);
                  },
                  itemBuilder: (_) => const [
                    PopupMenuItem(value: 'edit', child: Text('Изменить')),
                    PopupMenuItem(value: 'delete', child: Text('Удалить')),
                  ],
                ),
              ),
            ),
          )
          .toList(),
    1 =>
      _competencies
          .map(
            (item) => Card(
              child: ListTile(
                leading: Icon(
                  item['isCritical'] == true
                      ? Icons.star
                      : Icons.category_outlined,
                ),
                title: Text('${item['name']}'),
                subtitle: Text(
                  '${item['code']} · ${item['isCritical'] == true ? 'критичная' : 'обычная'}',
                ),
              ),
            ),
          )
          .toList(),
    2 =>
      _criteria
          .map(
            (item) => Card(
              child: Padding(
                padding: const EdgeInsets.all(16),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    Row(
                      children: [
                        Expanded(
                          child: Text(
                            '${item['competency']} · ${item['level']} · ${item['dimension']}',
                            style: Theme.of(context).textTheme.titleSmall,
                          ),
                        ),
                        const SizedBox(width: 8),
                        Chip(label: Text('${item['status'] ?? 'нет версии'}')),
                      ],
                    ),
                    const SizedBox(height: 8),
                    Text('${item['statement'] ?? 'Критерий без версии'}'),
                    const SizedBox(height: 8),
                    Text(
                      'Теги: ${[...(item['roles'] as List? ?? []), ...(item['technologies'] as List? ?? [])].join(', ')}',
                      style: Theme.of(context).textTheme.bodySmall,
                    ),
                    if (item['status'] == 'draft' || item['status'] == 'review')
                      Align(
                        alignment: Alignment.centerRight,
                        child: TextButton.icon(
                          onPressed: () => _review(item),
                          icon: const Icon(Icons.fact_check_outlined),
                          label: const Text('Проверить'),
                        ),
                      ),
                  ],
                ),
              ),
            ),
          )
          .toList(),
    3 =>
      _users
          .map(
            (item) => Card(
              child: ListTile(
                leading: const CircleAvatar(child: Icon(Icons.person_outline)),
                onTap: () => _showUserStats(item),
                title: Text('${item['displayName']}'),
                subtitle: Text(
                  '${item['email']} · ${((item['roles'] as List?) ?? []).join(', ')}',
                ),
                trailing: const Icon(Icons.query_stats_outlined),
              ),
            ),
          )
          .toList(),
    4 => _moderation.map((item) => Card(
      child: ListTile(
        leading: Icon(item['verdict'] == null ? Icons.rate_review_outlined : Icons.fact_check_outlined),
        title: Text('${item['candidate']} · ${item['role'] ?? 'Интервью'}'),
        subtitle: Text('${item['targetLevel'] ?? ''} · ${item['createdAt']} · ${item['verdict'] ?? 'Ожидает проверки'}'),
        onTap: () => _moderateInterview(item),
      ),
    )).toList(),
    _ => const <Widget>[],
  };

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(
      title: Text(_titles[_tab]),
      actions: [
        IconButton(
          tooltip: 'Выйти',
          onPressed: _logout,
          icon: const Icon(Icons.logout),
        ),
      ],
    ),
    body: SafeArea(
      child:
          _loading &&
              _profiles.isEmpty &&
              _competencies.isEmpty &&
              _criteria.isEmpty
          ? const Center(child: CircularProgressIndicator())
          : RefreshIndicator(
              onRefresh: _load,
              child: ListView(
                padding: const EdgeInsets.all(16),
                children: [
                  if (_error != null)
                    Card(
                      color: Theme.of(context).colorScheme.errorContainer,
                      child: Padding(
                        padding: const EdgeInsets.all(16),
                        child: Text(_error!),
                      ),
                    ),
                  if (_tab == 3 &&
                      _me?['roles'] is List &&
                      !((_me!['roles'] as List).contains('admin')))
                    const Card(
                      child: Padding(
                        padding: EdgeInsets.all(16),
                        child: Text(
                          'Учетными записями управляет только администратор.',
                        ),
                      ),
                    ),
                  if (_items().isEmpty)
                    Padding(
                      padding: const EdgeInsets.only(top: 40),
                      child: Center(
                        child: Text(
                          _loading ? 'Загружаю…' : 'Записей пока нет.',
                        ),
                      ),
                    ),
                  ..._items(),
                ],
              ),
            ),
    ),
    floatingActionButton:
        (_tab == 3 && _isAdmin) ||
            ((_tab == 0 || _tab == 1 || _tab == 2) && _canEditCatalog)
        ? FloatingActionButton.extended(
            onPressed: _createDialog,
            icon: const Icon(Icons.add),
            label: Text(switch (_tab) {
              0 => 'Профиль',
              1 => 'Компетенция',
              2 => 'Критерий',
              _ => 'Учетная запись',
            }),
          )
        : null,
    bottomNavigationBar: _availableTabs.length > 1
        ? NavigationBar(
      selectedIndex: _availableTabs.indexOf(_tab),
      onDestinationSelected: (value) {
        setState(() => _tab = _availableTabs[value]);
        _load();
      },
      destinations: [
        if (_availableTabs.contains(0)) const NavigationDestination(
          icon: Icon(Icons.badge_outlined),
          label: 'Профили',
        ),
        if (_availableTabs.contains(1)) const NavigationDestination(
          icon: Icon(Icons.category_outlined),
          label: 'Компетенции',
        ),
        if (_availableTabs.contains(2)) const NavigationDestination(
          icon: Icon(Icons.fact_check_outlined),
          label: 'Критерии',
        ),
        if (_availableTabs.contains(3)) const NavigationDestination(
          icon: Icon(Icons.people_outline),
          label: 'Доступы',
        ),
        if (_availableTabs.contains(4)) const NavigationDestination(
          icon: Icon(Icons.rate_review_outlined),
          label: 'Модерация',
        ),
      ],
    )
        : null,
  );
}

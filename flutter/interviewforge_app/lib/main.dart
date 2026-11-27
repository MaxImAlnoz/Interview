import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:flutter/material.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;
import 'package:shared_preferences/shared_preferences.dart';
import 'package:uuid/uuid.dart';

import 'screens/candidate_auth_page.dart';
import 'screens/candidate_profile_page.dart';
import 'screens/report_page.dart';
import 'screens/admin_login_page.dart' show adminTokenStorageKey;
import 'screens/admin_page.dart';

const apiBase = String.fromEnvironment(
  'API_BASE_URL',
  defaultValue: 'http://10.0.2.2:5181',
);
const demoMode = bool.fromEnvironment('DEMO_MODE');
const _apiRequestTimeout = Duration(seconds: 30);

class ApiException implements Exception {
  const ApiException(this.statusCode, this.title, this.detail);

  final int statusCode;
  final String? title;
  final String? detail;
}

void main() => runApp(const InterviewForgeApp());

class InterviewForgeApp extends StatelessWidget {
  const InterviewForgeApp({super.key});
  @override
  Widget build(BuildContext context) => MaterialApp(
    title: 'InterviewForge',
    debugShowCheckedModeBanner: false,
    theme: ThemeData(
      colorScheme: ColorScheme.fromSeed(
        seedColor: const Color(0xffa45d3f),
        brightness: Brightness.light,
        surface: const Color(0xfffaf7f2),
      ),
      scaffoldBackgroundColor: const Color(0xfffaf7f2),
      appBarTheme: const AppBarTheme(
        backgroundColor: Color(0xfffaf7f2),
        foregroundColor: Color(0xff292521),
        surfaceTintColor: Colors.transparent,
        centerTitle: false,
      ),
      cardTheme: CardThemeData(
        color: const Color(0xfffffdfa),
        surfaceTintColor: Colors.transparent,
        elevation: 0,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(20)),
      ),
      inputDecorationTheme: InputDecorationTheme(
        filled: true,
        fillColor: const Color(0xfffffdfa),
        border: OutlineInputBorder(borderRadius: BorderRadius.circular(14)),
        enabledBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(14),
          borderSide: const BorderSide(color: Color(0xffded6cb)),
        ),
      ),
      filledButtonTheme: FilledButtonThemeData(
        style: FilledButton.styleFrom(
          backgroundColor: const Color(0xff884c34),
          foregroundColor: Colors.white,
          minimumSize: const Size(0, 50),
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.circular(15),
          ),
        ),
      ),
      useMaterial3: true,
    ),
    home: const InterviewHome(),
  );
}

class InterviewHome extends StatefulWidget {
  const InterviewHome({super.key});
  @override
  State<InterviewHome> createState() => _InterviewHomeState();
}

class _InterviewHomeState extends State<InterviewHome> {
  final _client = http.Client();
  final _answer = TextEditingController();
  final _chatScroll = ScrollController();
  final _secureStorage = FlutterSecureStorage();
  List<Map<String, dynamic>> _profiles = [];
  List<Map<String, dynamic>> _technologies = [];
  final Set<String> _selectedTechnologyIds = {};
  String? _profileId, _interviewId, _error;
  String? _selectedRole;
  String _targetGrade = 'Junior';
  String _interviewLanguage = 'ru';
  Map<String, dynamic>? _interview;
  bool _busy = false;
  bool _profilesLoading = false;
  Timer? _poll;
  Timer? _reconnectTimer;
  StreamSubscription<String>? _events;
  int _streamGeneration = 0;
  int _reconnectAttempts = 0;
  String? _lastEventId;
  bool _refreshing = false;
  bool _answerRetryPending = false;
  bool _reportLoading = false;
  List<Map<String, dynamic>> _savedInterviews = [];
  String? _accountToken;
  String? _accountUserId;
  String? _candidateDisplayName;
  String? _candidateEmail;
  String _interviewMode = 'practice';
  String _questionType = 'practice';
  Map<String, dynamic>? _subscription;

  static const _pendingRequestIdKey = 'pending_interview_request_id';
  static const _pendingProfileIdKey = 'pending_interview_profile_id';
  static const _pendingAccessTokenKey = 'pending_interview_access_token';
  static const _accountTokenKey = 'candidate_access_token';
  static const _accountUserIdKey = 'candidate_user_id';
  static const _candidateNameKey = 'candidate_display_name';
  static const _candidateEmailKey = 'candidate_email';

  String get _interviewHistoryKey =>
      'interview_history_v2_${_accountUserId ?? 'unassigned'}';

  List<String> get _availableRoles =>
      _profiles
          .map((profile) => profile['role'] as String? ?? '')
          .where((role) => role.isNotEmpty)
          .toSet()
          .toList()
        ..sort();

  List<String> get _availableGrades => const ['Junior', 'Middle', 'Senior'];

  Map<String, dynamic>? get _selectedProfile {
    for (final profile in _profiles) {
      if (profile['role'] == _selectedRole) {
        return profile;
      }
    }
    return null;
  }

  String _roleLabel(String role) => switch (role.toLowerCase()) {
    'backend engineer' => 'Backend-разработка',
    'frontend engineer' => 'Frontend-разработка',
    'flutter mobile developer' => 'Мобильная разработка',
    'qa automation engineer' => 'Автоматизация тестирования',
    _ => role,
  };

  String _gradeLabel(String grade) => switch (grade) {
    'Junior' => 'Junior · начинающий',
    'Middle' => 'Middle · уверенный специалист',
    'Senior' => 'Senior · ведущий специалист',
    _ => grade,
  };

  String _accessTokenKey(String interviewId) =>
      'interview_access_token:$interviewId';
  String _pendingAnswerKey(String interviewId) => 'pending_answer:$interviewId';

  String _newAccessToken() {
    final random = Random.secure();
    final bytes = List<int>.generate(32, (_) => random.nextInt(256));
    return base64Url.encode(bytes).replaceAll('=', '');
  }

  Future<String?> _currentAccessToken() async {
    final interviewId = _interviewId;
    if (interviewId == null) return null;
    return _secureStorage.read(key: _accessTokenKey(interviewId));
  }

  Uri _uri(String path) => Uri.parse('$apiBase$path');
  ApiException _apiException(http.Response response) {
    String? title;
    String? detail;
    try {
      final body = jsonDecode(response.body);
      if (body is Map<String, dynamic>) {
        title = body['title'] as String?;
        detail = body['detail'] as String?;
      }
    } on FormatException {
      // Non-Problem-Details responses still carry a useful status code.
    }
    return ApiException(response.statusCode, title, detail);
  }

  Future<dynamic> _get(
    String path, {
    String? accessToken,
    String? sessionToken,
  }) async {
    final headers = <String, String>{};
    final token = sessionToken ?? accessToken;
    if (token != null) headers['Authorization'] = 'Bearer $token';
    final r = await _client
        .get(_uri(path), headers: headers)
        .timeout(_apiRequestTimeout);
    if (r.statusCode < 200 || r.statusCode >= 300) {
      throw _apiException(r);
    }
    return jsonDecode(r.body);
  }

  Future<dynamic> _post(
    String path,
    Map<String, dynamic> body, {
    String? accessToken,
    String? sessionToken,
  }) async {
    final headers = <String, String>{'Content-Type': 'application/json'};
    final token = sessionToken ?? accessToken;
    if (token != null) headers['Authorization'] = 'Bearer $token';
    final r = await _client
        .post(_uri(path), headers: headers, body: jsonEncode(body))
        .timeout(_apiRequestTimeout);
    if (r.statusCode < 200 || r.statusCode >= 300) {
      throw _apiException(r);
    }
    return r.body.isEmpty ? null : jsonDecode(r.body);
  }

  Future<dynamic> _put(
    String path,
    Map<String, dynamic> body, {
    required String sessionToken,
  }) async {
    final r = await _client
        .put(
          _uri(path),
          headers: {
            'Authorization': 'Bearer $sessionToken',
            'Content-Type': 'application/json',
          },
          body: jsonEncode(body),
        )
        .timeout(_apiRequestTimeout);
    if (r.statusCode < 200 || r.statusCode >= 300) throw _apiException(r);
    return jsonDecode(r.body);
  }

  String _friendlyError(Object error) => switch (error) {
    TimeoutException() =>
      'Сервер не ответил за 30 секунд. Проверьте соединение и повторите.',
    http.ClientException() =>
      'Не удалось связаться с API. Проверьте адрес сервера и сеть.',
    ApiException(:final statusCode, :final detail, :final title) =>
      detail ?? title ?? 'Ошибка API ($statusCode). Повторите попытку.',
    _ => '$error',
  };

  String _id() => const Uuid().v4();

  @override
  void initState() {
    super.initState();
    _restoreSession();
  }

  Future<void> _restoreSession() async {
    _accountToken = await _secureStorage.read(key: _accountTokenKey);
    if (_accountToken != null) {
      _accountUserId = await _secureStorage.read(key: _accountUserIdKey);
      _candidateDisplayName = await _secureStorage.read(key: _candidateNameKey);
      _candidateEmail = await _secureStorage.read(key: _candidateEmailKey);
      try {
        final profile = await _get(
          '/api/v1/account/me',
          sessionToken: _accountToken!,
        ) as Map<String, dynamic>;
        await _storeCandidate(profile);
      } catch (_) {
        // The normal session restore below reports connectivity or auth errors.
      }
    }
    final prefs = await SharedPreferences.getInstance();
    final savedHistory = _accountUserId == null
        ? const <String>[]
        : prefs.getStringList(_interviewHistoryKey) ?? const [];
    _savedInterviews = savedHistory
        .map((value) {
          try {
            final decoded = jsonDecode(value);
            return decoded is Map ? Map<String, dynamic>.from(decoded) : null;
          } on FormatException {
            return null;
          }
        })
        .whereType<Map<String, dynamic>>()
        .toList();
    final savedId = prefs.getString('active_interview_id');
    final activeOwner = prefs.getString('active_interview_owner_user_id');
    if (savedId != null &&
        _accountUserId != null &&
        activeOwner == _accountUserId) {
      final token = await _secureStorage.read(key: _accessTokenKey(savedId));
      if (token != null) {
        _interviewId = savedId;
        await _refresh();
        if (_interview != null) {
          _connect();
          _poll = Timer.periodic(const Duration(seconds: 3), (_) => _refresh());
        } else {
          _interviewId = null;
          await prefs.remove('active_interview_id');
        }
      } else {
        await prefs.remove('active_interview_id');
        await prefs.remove('active_interview_owner_user_id');
      }
    } else if (savedId != null) {
      await prefs.remove('active_interview_id');
      await prefs.remove('active_interview_owner_user_id');
    }
    if (mounted) setState(() {});
    if (_interviewId == null && _accountToken != null) {
      _profileId = await _secureStorage.read(key: _pendingProfileIdKey);
      if (mounted) setState(() {});
      await _loadProfiles();
      await _loadTechnologies();
      await _loadSubscription();
      await _loadAccountHistory();
    }
  }

  Future<void> _openCandidateAuth() async {
    final result = await Navigator.of(context).push<Map<String, dynamic>>(
      MaterialPageRoute(builder: (_) => const CandidateAuthPage()),
    );
    if (!mounted || result == null || result['accessToken'] is! String) return;
    final user = result['user'] is Map
        ? Map<String, dynamic>.from(result['user'] as Map)
        : <String, dynamic>{};
    final roles = (user['roles'] as List? ?? const [])
        .whereType<String>()
        .toSet();
    final token = result['accessToken'] as String;
    if (roles.contains('candidate')) {
      _accountToken = token;
      await _secureStorage.write(key: _accountTokenKey, value: token);
      await _secureStorage.delete(key: adminTokenStorageKey);
    } else if (roles.any(
      const {'admin', 'catalog_editor', 'expert_reviewer'}.contains,
    )) {
      await _secureStorage.write(key: adminTokenStorageKey, value: token);
      await _secureStorage.delete(key: _accountTokenKey);
      final prefs = await SharedPreferences.getInstance();
      await prefs.remove('active_interview_id');
      await prefs.remove('active_interview_owner_user_id');
      if (mounted) {
        await Navigator.of(context).push<void>(
          MaterialPageRoute(builder: (_) => AdminPage(token: token)),
        );
      }
      return;
    } else {
      setState(() => _error = 'У этой учётной записи нет доступной роли.');
      return;
    }
    await _storeCandidate(user);
    final prefs = await SharedPreferences.getInstance();
    setState(() {
      _savedInterviews = [];
      _error = null;
      _subscription = null;
    });
    await prefs.remove('active_interview_id');
    await prefs.remove('active_interview_owner_user_id');
    await _loadProfiles();
    await _loadTechnologies();
    await _loadSubscription();
    await _loadAccountHistory();
  }

  Future<void> _logoutCandidate() async {
    final token = _accountToken;
    if (token != null) {
      try {
        await _post('/api/v1/auth/logout', {}, sessionToken: token);
      } catch (_) {}
    }
    await _secureStorage.delete(key: _accountTokenKey);
    await _secureStorage.delete(key: _accountUserIdKey);
    await _secureStorage.delete(key: _candidateNameKey);
    await _secureStorage.delete(key: _candidateEmailKey);
    final prefs = await SharedPreferences.getInstance();
    await prefs.remove('active_interview_id');
    await prefs.remove('active_interview_owner_user_id');
    if (!mounted) return;
    setState(() {
      _savedInterviews = [];
      _accountToken = null;
      _accountUserId = null;
      _candidateDisplayName = null;
      _candidateEmail = null;
      _subscription = null;
      _profileId = null;
    });
  }

  Future<void> _storeCandidate(Map<String, dynamic> user) async {
    final id = user['id']?.toString();
    final name = user['displayName']?.toString();
    final email = user['email']?.toString();
    if (id == null || id.isEmpty) return;
    _accountUserId = id;
    _candidateDisplayName = name;
    _candidateEmail = email;
    await _secureStorage.write(key: _accountUserIdKey, value: id);
    if (name != null) {
      await _secureStorage.write(key: _candidateNameKey, value: name);
    }
    if (email != null) {
      await _secureStorage.write(key: _candidateEmailKey, value: email);
    }
  }

  Future<bool> _updateCandidateName(String name) async {
    final token = _accountToken;
    if (token == null) return false;
    try {
      final user = await _put('/api/v1/account/me', {
        'displayName': name,
      }, sessionToken: token) as Map<String, dynamic>;
      await _storeCandidate(user);
      if (mounted) setState(() {});
      return true;
    } catch (error) {
      if (mounted) setState(() => _error = _friendlyError(error));
      return false;
    }
  }

  Future<void> _openCandidateProfile() async {
    final token = _accountToken;
    if (token == null) return;
    try {
      final profile = await _get(
        '/api/v1/account/me',
        sessionToken: token,
      ) as Map<String, dynamic>;
      await _storeCandidate(profile);
      if (!mounted) return;
      await Navigator.of(context).push<void>(
        MaterialPageRoute(
          builder: (_) => CandidateProfilePage(
            displayName: _candidateDisplayName ?? 'Кандидат',
            email: _candidateEmail ?? '',
            profileCreatedAt: DateTime.tryParse(
              profile['createdAt']?.toString() ?? '',
            ),
            interviewsCompleted:
                (profile['interviewsCount'] as num?)?.toInt() ??
                _savedInterviews.length,
            interviews: _savedInterviews,
            planName: _subscription?['planName']?.toString() ?? 'Бесплатный',
            interviewsRemaining:
                (_subscription?['interviewsRemaining'] as num?)?.toInt() ?? 0,
            monthlyInterviewLimit:
                (_subscription?['monthlyInterviewLimit'] as num?)?.toInt() ?? 0,
            onUpdateName: _updateCandidateName,
            onPlans: _showSubscriptionPlans,
            onLogout: _logoutCandidate,
          ),
        ),
      );
      if (mounted && _accountToken != null) {
        await _loadSubscription();
        await _loadAccountHistory();
      }
    } catch (error) {
      if (mounted) setState(() => _error = _friendlyError(error));
    }
  }

  Future<void> _loadSubscription() async {
    final token = _accountToken;
    if (token == null) return;
    try {
      final value = await _get('/api/v1/subscription/me', sessionToken: token);
      if (mounted && value is Map) {
        setState(() {
          _subscription = Map<String, dynamic>.from(value);
          final allowed = (_subscription!['allowedModes'] as List? ?? const [])
              .whereType<String>()
              .toList();
          if (!allowed.contains(_interviewMode) && allowed.isNotEmpty) {
            _interviewMode = allowed.first;
          }
        });
      }
    } catch (error) {
      if (error is ApiException && error.statusCode == 401) {
        await _secureStorage.delete(key: _accountTokenKey);
        if (mounted) {
          setState(() {
            _accountToken = null;
            _subscription = null;
            _error = 'Сессия истекла. Войдите снова.';
          });
        }
      } else if (mounted) {
        setState(() => _error = _friendlyError(error));
      }
    }
  }

  Future<void> _loadAccountHistory() async {
    final token = _accountToken;
    if (token == null) return;
    try {
      final response =
          await _get('/api/v1/interviews/mine', sessionToken: token) as List;
      final accountHistory =
          response
              .whereType<Map>()
              .map((raw) => Map<String, dynamic>.from(raw))
              .toList()
            ..sort(
              (a, b) => (b['createdAt'] as String? ?? '').compareTo(
                a['createdAt'] as String? ?? '',
              ),
            );
      if (mounted) {
        setState(() => _savedInterviews = accountHistory.take(50).toList());
        await (await SharedPreferences.getInstance()).setStringList(
          _interviewHistoryKey,
          _savedInterviews.map(jsonEncode).toList(),
        );
      }
    } catch (error) {
      if (mounted) setState(() => _error = _friendlyError(error));
    }
  }

  Future<void> _showSubscriptionPlans() async {
    final token = _accountToken;
    if (token == null) return;
    try {
      final plans = (await _get('/api/v1/subscription/plans') as List)
          .whereType<Map>()
          .map(Map<String, dynamic>.from)
          .toList();
      if (!mounted) return;
      await showModalBottomSheet<void>(
        context: context,
        isScrollControlled: true,
        builder: (sheetContext) => SafeArea(
          child: ListView(
            shrinkWrap: true,
            padding: const EdgeInsets.all(20),
            children: [
              Text(
                'Тарифы',
                style: Theme.of(sheetContext).textTheme.headlineSmall,
              ),
              const SizedBox(height: 8),
              const Text(
                'В учебной версии тариф включается демонстрационно; платежи не подключены.',
              ),
              const SizedBox(height: 12),
              for (final plan in plans)
                Card(
                  child: ListTile(
                    title: Text('${plan['name']} · ${plan['priceRub']} ₽/мес.'),
                    subtitle: Text(
                      '${plan['monthlyInterviewLimit']} интервью в месяц · до ${plan['maxTurns']} вопросов · режимы: ${(plan['allowedModes'] as List? ?? []).join(', ')}',
                    ),
                    trailing: plan['code'] == _subscription?['planCode']
                        ? const Icon(Icons.check_circle_outline)
                        : null,
                    onTap: () async {
                      Navigator.pop(sheetContext);
                      try {
                        await _post('/api/v1/subscription/activate', {
                          'planCode': plan['code'],
                        }, sessionToken: token);
                        await _loadSubscription();
                      } catch (error) {
                        if (mounted) {
                          setState(() => _error = _friendlyError(error));
                        }
                      }
                    },
                  ),
                ),
            ],
          ),
        ),
      );
    } catch (error) {
      if (mounted) setState(() => _error = _friendlyError(error));
    }
  }

  Future<void> _loadProfiles() async {
    if (_profilesLoading) return;
    if (mounted) setState(() => _profilesLoading = true);
    try {
      final data = await _get('/api/v1/profiles') as List<dynamic>;
      if (mounted) {
        setState(() {
          _profiles = data.cast<Map<String, dynamic>>();
          if (!_availableRoles.contains(_selectedRole)) {
            _selectedRole = _availableRoles.isEmpty
                ? null
                : _availableRoles.first;
          }
          if (!_availableGrades.contains(_targetGrade) &&
              _availableGrades.isNotEmpty) {
            _targetGrade = _availableGrades.first;
          }
          _syncProfileSelection(resetStack: _selectedTechnologyIds.isEmpty);
          _error = null;
        });
      }
    } catch (e) {
      if (mounted) setState(() => _error = _friendlyError(e));
    } finally {
      if (mounted) setState(() => _profilesLoading = false);
    }
  }

  Future<void> _loadTechnologies() async {
    try {
      final data = await _get('/api/v1/technologies') as List<dynamic>;
      if (mounted) {
        setState(() => _technologies = data.cast<Map<String, dynamic>>());
      }
    } catch (error) {
      if (mounted) setState(() => _error = _friendlyError(error));
    }
  }

  void _syncProfileSelection({bool resetStack = false}) {
    final match = _selectedProfile;
    if (match == null) {
      _profileId = null;
      return;
    }
    _profileId = match['id'] as String?;
    if (resetStack) {
      _selectedTechnologyIds
        ..clear()
        ..addAll(
          (match['technologies'] as List? ?? const [])
              .whereType<Map>()
              .map((item) => item['id']?.toString())
              .whereType<String>(),
        );
    }
  }

  Future<void> _create() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final accountToken = _accountToken;
      if (accountToken == null) {
        throw StateError('Сначала войдите или создайте аккаунт');
      }
      if (_profileId == null) throw StateError('Сначала выберите профиль');
      var requestId = await _secureStorage.read(key: _pendingRequestIdKey);
      var accessToken = await _secureStorage.read(key: _pendingAccessTokenKey);
      final technologyIds = _selectedTechnologyIds.toList()..sort();
      final selectionKey = jsonEncode({
        'profileId': _profileId,
        'targetLevel': _targetGrade,
        'technologyIds': technologyIds,
        'interviewLanguage': _interviewLanguage,
        'mode': _interviewMode,
        'questionType': _questionType,
      });
      final pendingProfile = await _secureStorage.read(
        key: _pendingProfileIdKey,
      );
      if (requestId == null ||
          accessToken == null ||
          pendingProfile != selectionKey) {
        requestId = _id();
        accessToken = _newAccessToken();
        await _secureStorage.write(
          key: _pendingProfileIdKey,
          value: selectionKey,
        );
        await _secureStorage.write(key: _pendingRequestIdKey, value: requestId);
        await _secureStorage.write(
          key: _pendingAccessTokenKey,
          value: accessToken,
        );
      }
      final r = await _post('/api/v1/interviews', {
        'profileId': _profileId,
        'clientRequestId': requestId,
        'accessToken': accessToken,
        'mode': _interviewMode,
        'questionType': _questionType,
        'targetLevel': _targetGrade,
        'technologyIds': technologyIds,
        'interviewLanguage': _interviewLanguage,
      }, sessionToken: accountToken) as Map<String, dynamic>;
      await _loadSubscription();
      _interviewId = r['interviewId'] as String;
      await _secureStorage.write(
        key: _accessTokenKey(_interviewId!),
        value: accessToken,
      );
      final profileName = _selectedRole == null
          ? 'Интервью'
          : '${_roleLabel(_selectedRole!)} · ${_gradeLabel(_targetGrade)}';
      _savedInterviews.removeWhere((item) => item['id'] == _interviewId);
      _savedInterviews.insert(0, {
        'id': _interviewId,
        'profile': profileName,
        'createdAt': DateTime.now().toUtc().toIso8601String(),
      });
      if (_savedInterviews.length > 30) {
        final expired = _savedInterviews.skip(30).toList();
        _savedInterviews = _savedInterviews.take(30).toList();
        for (final item in expired) {
          final expiredId = item['id'] as String?;
          if (expiredId != null) {
            await _secureStorage.delete(key: _accessTokenKey(expiredId));
            await _secureStorage.delete(key: _pendingAnswerKey(expiredId));
          }
        }
      }
      await (await SharedPreferences.getInstance()).setStringList(
        _interviewHistoryKey,
        _savedInterviews.map(jsonEncode).toList(),
      );
      await (await SharedPreferences.getInstance()).setString(
        'active_interview_id',
        _interviewId!,
      );
      await (await SharedPreferences.getInstance()).setString(
        'active_interview_owner_user_id',
        _accountUserId ?? '',
      );
      await _secureStorage.delete(key: _pendingProfileIdKey);
      await _secureStorage.delete(key: _pendingRequestIdKey);
      await _secureStorage.delete(key: _pendingAccessTokenKey);
      await _refresh();
      _connect();
      _poll = Timer.periodic(const Duration(seconds: 3), (_) => _refresh());
    } catch (e) {
      _error = _friendlyError(e);
    } finally {
      if (mounted) {
        setState(() {
          _busy = false;
        });
      }
    }
  }

  Future<void> _refresh() async {
    final interviewId = _interviewId;
    if (interviewId == null || _refreshing) return;
    _refreshing = true;
    try {
      final accessToken = await _secureStorage.read(
        key: _accessTokenKey(interviewId),
      );
      if (accessToken == null) {
        throw StateError('Ключ доступа интервью не найден');
      }
      final data = await _get(
        '/api/v1/interviews/$interviewId',
        accessToken: accessToken,
      ) as Map<String, dynamic>;
      await _reconcilePendingAnswer(interviewId, data);
      if (mounted && _interviewId == interviewId) {
        final shouldScroll = _historyChanged(data);
        setState(() => _interview = data);
        if (shouldScroll) _scrollChatToLatest();
      }
    } catch (e) {
      if (mounted && _interviewId == interviewId) {
        setState(() => _error = _friendlyError(e));
      }
    } finally {
      _refreshing = false;
    }
  }

  bool _historyChanged(Map<String, dynamic> nextInterview) {
    final previous = _jsonList(_interview?['turns']);
    final next = _jsonList(nextInterview['turns']);
    if (previous.length != next.length) return true;
    if (next.isEmpty) return false;
    final oldLast = previous.last;
    final newLast = next.last;
    return oldLast['question'] != newLast['question'] ||
        oldLast['answer'] != newLast['answer'];
  }

  void _scrollChatToLatest() {
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (!mounted || !_chatScroll.hasClients) return;
      unawaited(
        _chatScroll.animateTo(
          _chatScroll.position.maxScrollExtent,
          duration: const Duration(milliseconds: 250),
          curve: Curves.easeOut,
        ),
      );
    });
  }

  Future<void> _reconcilePendingAnswer(
    String interviewId,
    Map<String, dynamic> interview,
  ) async {
    final key = _pendingAnswerKey(interviewId);
    final raw = await _secureStorage.read(key: key);
    if (raw == null) {
      _answerRetryPending = false;
      return;
    }

    try {
      final pending = jsonDecode(raw) as Map<String, dynamic>;
      final currentTurn = interview['turn'] as Map<String, dynamic>?;
      final stillAwaiting =
          currentTurn != null &&
          currentTurn['id'] == pending['turnId'] &&
          currentTurn['status'] == 'awaiting_answer';
      if (stillAwaiting) {
        _answer.text = pending['text'] as String;
        _answerRetryPending = true;
        return;
      }
    } catch (_) {
      // A corrupt local retry record must not prevent the interview from loading.
    }

    await _secureStorage.delete(key: key);
    if (_answerRetryPending) _answer.clear();
    _answerRetryPending = false;
  }

  void _connect() {
    _reconnectTimer?.cancel();
    _reconnectTimer = null;
    _events?.cancel();
    final generation = ++_streamGeneration;
    _reconnectAttempts = 0;
    _lastEventId ??= '${_interview?['lastEventSeq'] ?? 0}';
    unawaited(_openEventStream(generation));
  }

  Future<void> _openEventStream(int generation) async {
    final interviewId = _interviewId;
    if (!mounted || interviewId == null || generation != _streamGeneration) {
      return;
    }
    try {
      final after = _lastEventId ?? '${_interview?['lastEventSeq'] ?? 0}';
      final uri = _uri('/api/v1/interviews/$interviewId/stream')
          .replace(queryParameters: {'after': after});
      final request = http.Request('GET', uri)
        ..headers['Accept'] = 'text/event-stream'
        ..headers['Last-Event-ID'] = after;
      final accessToken = await _secureStorage.read(
        key: _accessTokenKey(interviewId),
      );
      if (accessToken == null) {
        throw StateError('Ключ доступа интервью не найден');
      }
      request.headers['Authorization'] = 'Bearer $accessToken';
      final response = await _client.send(request).timeout(_apiRequestTimeout);
      if (generation != _streamGeneration) {
        await response.stream.listen((_) {}).cancel();
        return;
      }
      if (response.statusCode != 200) {
        await response.stream.listen((_) {}).cancel();
        throw StateError('SSE API ${response.statusCode}');
      }

      final data = <String>[];
      String? eventId;
      _events = response.stream
          .transform(utf8.decoder)
          .transform(const LineSplitter())
          .listen(
            (line) {
              if (generation != _streamGeneration) return;
              if (line.isEmpty) {
                if (data.isNotEmpty) {
                  if (eventId?.isNotEmpty == true) _lastEventId = eventId;
                  data.clear();
                  eventId = null;
                  _reconnectAttempts = 0;
                  unawaited(_refresh());
                }
                return;
              }
              if (line.startsWith(':')) {
                _reconnectAttempts = 0;
                return;
              }
              final separator = line.indexOf(':');
              final field = separator < 0 ? line : line.substring(0, separator);
              var value = separator < 0 ? '' : line.substring(separator + 1);
              if (value.startsWith(' ')) value = value.substring(1);
              if (field == 'id' && !value.contains('\u0000')) eventId = value;
              if (field == 'data') data.add(value);
            },
            onError: (_) => _scheduleReconnect(generation),
            onDone: () => _scheduleReconnect(generation),
            cancelOnError: true,
          );
    } catch (_) {
      _scheduleReconnect(generation);
    }
  }

  void _scheduleReconnect(int generation) {
    if (!mounted ||
        generation != _streamGeneration ||
        _reconnectTimer != null) {
      return;
    }
    _events = null;
    unawaited(_refresh());
    final exponent = _reconnectAttempts.clamp(0, 5).toInt();
    final delay = Duration(seconds: 1 << exponent);
    _reconnectAttempts++;
    _reconnectTimer = Timer(delay, () {
      _reconnectTimer = null;
      unawaited(_openEventStream(generation));
    });
  }

  Future<void> _send() async {
    final turn = _interview?['turn'] as Map<String, dynamic>?;
    var text = _answer.text.trim();
    if (turn == null || text.isEmpty) return;
    final interviewId = _interviewId;
    if (interviewId == null) return;

    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final retryKey = _pendingAnswerKey(interviewId);
      var clientMessageId = _id();
      if (_answerRetryPending) {
        final raw = await _secureStorage.read(key: retryKey);
        if (raw != null) {
          final pending = jsonDecode(raw) as Map<String, dynamic>;
          if (pending['turnId'] == turn['id']) {
            clientMessageId = pending['clientMessageId'] as String;
            text = pending['text'] as String;
            _answer.text = text;
          }
        }
      }
      await _secureStorage.write(
        key: retryKey,
        value: jsonEncode({
          'turnId': turn['id'],
          'clientMessageId': clientMessageId,
          'text': text,
        }),
      );
      _answerRetryPending = true;

      final accessToken = await _currentAccessToken();
      if (accessToken == null) {
        throw StateError('Ключ доступа интервью не найден');
      }
      await _post('/api/v1/interviews/$interviewId/answers', {
        'turnId': turn['id'],
        'clientMessageId': clientMessageId,
        'text': text,
      }, accessToken: accessToken);
      await _secureStorage.delete(key: retryKey);
      _answerRetryPending = false;
      _answer.clear();
      await _refresh();
    } catch (e) {
      _error = _friendlyError(e);
      await _refresh();
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _finish() async {
    if (_busy) return;
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: const Text('Завершить интервью?'),
        content: const Text(
          'Новые вопросы больше не появятся. После проверки уже отправленных ответов сформируется отчёт.',
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(dialogContext, false),
            child: const Text('Продолжить интервью'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(dialogContext, true),
            child: const Text('Завершить'),
          ),
        ],
      ),
    );
    if (confirmed != true || !mounted) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final accessToken = await _currentAccessToken();
      if (accessToken == null) {
        throw StateError('Ключ доступа интервью не найден');
      }
      await _post(
        '/api/v1/interviews/$_interviewId/finish',
        {},
        accessToken: accessToken,
      );
      await _refresh();
    } catch (e) {
      if (mounted) setState(() => _error = _friendlyError(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  void dispose() {
    _poll?.cancel();
    _reconnectTimer?.cancel();
    _streamGeneration++;
    _events?.cancel();
    _answer.dispose();
    _chatScroll.dispose();
    _client.close();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return _interviewId == null ? _startPage() : _interviewPage();
  }

  Widget _startPage() => Scaffold(
    backgroundColor: const Color(0xfffaf7f2),
    appBar: AppBar(
      title: const Text('InterviewForge'),
      actions: [
        if (_accountToken != null)
          IconButton(
            tooltip: 'Мой профиль',
            onPressed: _openCandidateProfile,
            icon: const Icon(Icons.account_circle_outlined),
          ),
      ],
    ),
    body: SafeArea(child: _start()),
  );

  Widget _interviewPage() {
    final state = _interview;
    final turn = state?['turn'] as Map<String, dynamic>?;
    final status = state?['status'] as String? ?? 'active';
    final history = (state?['turns'] as List<dynamic>? ?? const [])
        .cast<Map<String, dynamic>>();
    final hasVisibleMessages = history.any(
      (item) => item['question'] != null || item['answer'] != null,
    );
    return Scaffold(
      backgroundColor: const Color(0xfffaf7f2),
      appBar: AppBar(
        title: const Text('Интервью', overflow: TextOverflow.ellipsis),
        actions: [
          if (status == 'active' && _interviewId != null)
            IconButton(
              tooltip: 'Завершить интервью',
              onPressed: _busy ? null : _finish,
              icon: const Icon(Icons.flag_outlined),
            ),
        ],
      ),
      body: SafeArea(
        child: Column(
          children: [
            if (_error != null) _errorView(),
            if (demoMode) _demoBanner(),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 4),
              child: Align(
                alignment: Alignment.centerLeft,
                child: Text(
                  _label(status),
                  style: Theme.of(context).textTheme.titleLarge,
                  softWrap: true,
                ),
              ),
            ),
            Expanded(
              child: ListView(
                controller: _chatScroll,
                padding: const EdgeInsets.all(16),
                children: [
                  for (final item in history) ...[
                    if (item['question'] != null)
                      _bubble(
                        'Вопрос · ход ${item['seq']}',
                        '${item['question']}',
                        false,
                      ),
                    if (item['answer'] != null)
                      _bubble('Ваш ответ', '${item['answer']}', true),
                  ],
                  if (!hasVisibleMessages && status == 'active')
                    _waitingCard(turn),
                  if (status == 'completed') _completedCard(),
                  if (status == 'finishing') _finishingCard(),
                  if (status == 'failed' || status == 'abandoned')
                    _stoppedCard(state),
                  if (!hasVisibleMessages &&
                      status != 'active' &&
                      status != 'completed' &&
                      status != 'failed' &&
                      status != 'abandoned')
                    _waitingCard(turn),
                ],
              ),
            ),
            if (status == 'active' && turn?['status'] == 'awaiting_answer')
              _composer(),
          ],
        ),
      ),
    );
  }

  Widget _waitingCard(Map<String, dynamic>? turn) => Card(
    child: Padding(
      padding: const EdgeInsets.all(20),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SizedBox.square(
            dimension: 22,
            child: CircularProgressIndicator(strokeWidth: 2.5),
          ),
          const SizedBox(width: 14),
          Expanded(
            child: Text(
              turn?['status'] == 'generating'
                  ? 'Готовлю следующий вопрос…'
                  : 'Подключаю интервью…',
              softWrap: true,
            ),
          ),
        ],
      ),
    ),
  );

  Widget _completedCard() => Card(
    child: Padding(
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          const Text(
            'Интервью завершено. Результаты готовы.',
            softWrap: true,
            style: TextStyle(fontWeight: FontWeight.w600),
          ),
          const SizedBox(height: 12),
          FilledButton.icon(
            onPressed: _reportLoading ? null : _showReport,
            icon: _reportLoading
                ? const SizedBox.square(
                    dimension: 18,
                    child: CircularProgressIndicator(strokeWidth: 2),
                  )
                : const Icon(Icons.assessment_outlined),
            label: Text(_reportLoading ? 'Готовлю отчёт…' : 'Открыть отчёт'),
          ),
          TextButton(
            onPressed: _newInterview,
            child: const Text('Начать новое интервью'),
          ),
        ],
      ),
    ),
  );

  Widget _finishingCard() => Card(
    color: Theme.of(context).colorScheme.secondaryContainer,
    child: Padding(
      padding: const EdgeInsets.all(20),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const Row(
            children: [
              SizedBox.square(
                dimension: 20,
                child: CircularProgressIndicator(strokeWidth: 2.5),
              ),
              SizedBox(width: 12),
              Expanded(
                child: Text(
                  'Проверяю ответы и собираю отчёт…',
                  style: TextStyle(fontWeight: FontWeight.w600),
                ),
              ),
            ],
          ),
          const SizedBox(height: 12),
          Text(
            'Это может занять несколько минут. Не закрывайте интервью: экран обновится, когда отчёт будет готов.',
            style: Theme.of(context).textTheme.bodyMedium,
          ),
        ],
      ),
    ),
  );

  Widget _stoppedCard(Map<String, dynamic>? state) => Card(
    color: Theme.of(context).colorScheme.errorContainer,
    child: Padding(
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          const Text(
            'Интервью остановлено',
            style: TextStyle(fontWeight: FontWeight.w600),
          ),
          const SizedBox(height: 8),
          Text(
            _failureLabel(state?['failureReason'] as String?) ??
                'Можно начать новое интервью и попробовать ещё раз.',
            softWrap: true,
          ),
          const SizedBox(height: 12),
          FilledButton.icon(
            onPressed: _newInterview,
            icon: const Icon(Icons.refresh),
            label: const Text('Начать новое интервью'),
          ),
        ],
      ),
    ),
  );

  Widget _start() => Center(
    child: SingleChildScrollView(
      padding: const EdgeInsets.all(22),
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 520),
        child: Card(
          child: Padding(
            padding: const EdgeInsets.all(24),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                const Text(
                  'ПРАКТИКА СОБЕСЕДОВАНИЙ',
                  style: TextStyle(
                    color: Color(0xff884c34),
                    fontWeight: FontWeight.bold,
                  ),
                ),
                const SizedBox(height: 14),
                Text(
                  'Проверьте свои навыки',
                  style: Theme.of(context).textTheme.headlineMedium,
                ),
                const SizedBox(height: 12),
                const Text(
                  'Выберите направление, грейд и стек технологий. Язык вопросов настраивается отдельно.',
                ),
                if (demoMode) ...[const SizedBox(height: 12), _demoBanner()],
                const SizedBox(height: 20),
                if (_error != null) _errorView(),
                if (_accountToken == null) ...[
                  const Card(
                    child: Padding(
                      padding: EdgeInsets.all(14),
                      child: Text(
                        'Войдите в аккаунт, чтобы сохранять историю интервью и использовать тарифные лимиты.',
                      ),
                    ),
                  ),
                  FilledButton.icon(
                    onPressed: _openCandidateAuth,
                    icon: const Icon(Icons.login),
                    label: const Text('Войти или зарегистрироваться'),
                  ),
                ] else ...[
                  _candidateOverviewCard(),
                  _subscriptionCard(),
                  const SizedBox(height: 12),
                  if (_profilesLoading)
                    const LinearProgressIndicator()
                  else if (_profiles.isEmpty)
                    OutlinedButton.icon(
                      onPressed: _loadProfiles,
                      icon: const Icon(Icons.refresh),
                      label: const Text('Загрузить профили повторно'),
                    )
                  else ...[
                    DropdownButtonFormField<String>(
                      initialValue: _selectedRole,
                      isExpanded: true,
                      decoration: const InputDecoration(
                        labelText: 'Направление',
                        border: OutlineInputBorder(),
                      ),
                      items: _availableRoles
                          .map(
                            (role) => DropdownMenuItem(
                              value: role,
                              child: Text(
                                _roleLabel(role),
                                maxLines: 1,
                                overflow: TextOverflow.ellipsis,
                              ),
                            ),
                          )
                          .toList(),
                      onChanged: (role) => setState(() {
                        _selectedRole = role;
                        _syncProfileSelection(resetStack: true);
                      }),
                    ),
                    const SizedBox(height: 12),
                  ],
                  if (_selectedRole != null) ...[
                    const SizedBox(height: 14),
                    DropdownButtonFormField<String>(
                      initialValue: _targetGrade,
                      isExpanded: true,
                      decoration: const InputDecoration(
                        labelText: 'Грейд',
                        border: OutlineInputBorder(),
                      ),
                      items: _availableGrades
                          .map(
                            (grade) => DropdownMenuItem(
                              value: grade,
                              child: Text(_gradeLabel(grade)),
                            ),
                          )
                          .toList(),
                      onChanged: (grade) => setState(() {
                        if (grade == null) return;
                        _targetGrade = grade;
                        _syncProfileSelection(resetStack: true);
                      }),
                    ),
                    const SizedBox(height: 14),
                    InputDecorator(
                      decoration: const InputDecoration(
                        labelText: 'Стек технологий',
                        border: OutlineInputBorder(),
                        alignLabelWithHint: true,
                      ),
                      child: _technologies.isEmpty
                          ? const LinearProgressIndicator()
                          : Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                for (final category in _technologies
                                    .map((t) => '${t['category'] ?? 'Другое'}')
                                    .toSet()) ...[
                                  Padding(
                                    padding: const EdgeInsets.only(
                                      top: 8,
                                      bottom: 4,
                                    ),
                                    child: Text(
                                      category,
                                      style: Theme.of(context)
                                          .textTheme
                                          .labelLarge,
                                    ),
                                  ),
                                  Wrap(
                                    spacing: 8,
                                    runSpacing: 4,
                                    children: [
                                      for (final technology in _technologies
                                          .where((t) =>
                                              '${t['category'] ?? 'Другое'}' ==
                                              category))
                                        FilterChip(
                                          label: Text('${technology['name']}'),
                                          selected: _selectedTechnologyIds
                                              .contains('${technology['id']}'),
                                          onSelected: _busy
                                              ? null
                                              : (selected) => setState(() {
                                                  final id =
                                                      '${technology['id']}';
                                                  if (selected) {
                                                    _selectedTechnologyIds
                                                        .add(id);
                                                  } else if (_selectedTechnologyIds
                                                          .length >
                                                      1) {
                                                    _selectedTechnologyIds
                                                        .remove(id);
                                                  }
                                                }),
                                        ),
                                    ],
                                  ),
                                ],
                              ],
                            ),
                    ),
                    const SizedBox(height: 14),
                    DropdownButtonFormField<String>(
                      initialValue: _interviewLanguage,
                      isExpanded: true,
                      decoration: const InputDecoration(
                        labelText: 'Язык вопросов',
                        border: OutlineInputBorder(),
                      ),
                      items: const [
                        DropdownMenuItem(value: 'ru', child: Text('Русский')),
                        DropdownMenuItem(value: 'en', child: Text('English')),
                      ],
                      onChanged: _busy
                          ? null
                          : (value) => setState(
                              () => _interviewLanguage = value ?? 'ru',
                            ),
                    ),
                  ],
                  const SizedBox(height: 16),
                  DropdownButtonFormField<String>(
                    initialValue: _questionType,
                    isExpanded: true,
                    decoration: const InputDecoration(
                      labelText: 'Тип вопросов',
                      border: OutlineInputBorder(),
                    ),
                    items: const [
                      DropdownMenuItem(value: 'theory', child: Text('Теория · фундаментальные знания')),
                      DropdownMenuItem(value: 'practice', child: Text('Практика · рабочие ситуации')),
                    ],
                    onChanged: _busy ? null : (value) => setState(() => _questionType = value ?? 'practice'),
                  ),
                  const SizedBox(height: 14),
                  DropdownButtonFormField<String>(
                    initialValue: _interviewMode,
                    isExpanded: true,
                    decoration: const InputDecoration(
                      labelText: 'Формат интервью',
                      border: OutlineInputBorder(),
                    ),
                    items: [
                      for (final entry in const {
                        'quick': 'Разминка · до 5 вопросов',
                        'practice': 'Обычное · адаптивные уточнения',
                        'mock': 'Полная симуляция · без подсказок',
                      }.entries)
                        if ((_subscription?['allowedModes'] as List? ??
                                const [])
                            .contains(entry.key))
                          DropdownMenuItem(
                            value: entry.key,
                            child: Text(
                              entry.value,
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                            ),
                          ),
                    ],
                    onChanged: _busy
                        ? null
                        : (value) => setState(
                            () => _interviewMode = value ?? _interviewMode,
                          ),
                  ),
                  const SizedBox(height: 16),
                  FilledButton(
                    onPressed:
                        _busy ||
                            _profileId == null ||
                            _selectedTechnologyIds.isEmpty ||
                            _subscription == null ||
                            ((_subscription?['interviewsRemaining'] as num?)
                                        ?.toInt() ??
                                    0) ==
                                0
                        ? null
                        : _create,
                    child: Text(_busy ? 'Подключаюсь…' : 'Начать интервью'),
                  ),
                ],
                if (_savedInterviews.isNotEmpty) ...[
                  const SizedBox(height: 22),
                  const Divider(),
                  const SizedBox(height: 8),
                  Text(
                    'Мои интервью',
                    style: Theme.of(context).textTheme.titleMedium,
                  ),
                  const SizedBox(height: 8),
                  for (final item in _savedInterviews.take(8))
                    ListTile(
                      contentPadding: EdgeInsets.zero,
                      leading: const Icon(Icons.history),
                      title: Text(
                        '${item['profile'] ?? 'Интервью'}',
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                      ),
                      subtitle: Text(
                        _historyDate(item['createdAt'] as String?),
                      ),
                      trailing: const Icon(Icons.chevron_right),
                      onTap: () => _openSavedInterview(item),
                    ),
                ],
              ],
            ),
          ),
        ),
      ),
    ),
  );

  Future<void> _newInterview() async {
    _poll?.cancel();
    _reconnectTimer?.cancel();
    _reconnectTimer = null;
    _streamGeneration++;
    await _events?.cancel();
    // Keep each interview capability in secure storage so its report remains
    // available from the on-device history.
    final prefs = await SharedPreferences.getInstance();
    await prefs.remove('active_interview_id');
    await prefs.remove('active_interview_owner_user_id');
    if (!mounted) return;
    setState(() {
      _interviewId = null;
      _interview = null;
      _lastEventId = null;
      _answerRetryPending = false;
      _profileId = null;
      _error = null;
    });
    await _loadProfiles();
    await _loadTechnologies();
  }

  String _historyDate(String? value) {
    final date = DateTime.tryParse(value ?? '')?.toLocal();
    if (date == null) return 'Дата неизвестна';
    final day = date.day.toString().padLeft(2, '0');
    final month = date.month.toString().padLeft(2, '0');
    final hour = date.hour.toString().padLeft(2, '0');
    final minute = date.minute.toString().padLeft(2, '0');
    return '$day.$month.${date.year} · $hour:$minute';
  }

  Future<void> _openSavedInterview(Map<String, dynamic> item) async {
    final id = item['id'] as String?;
    if (id == null) return;
    final token = await _secureStorage.read(key: _accessTokenKey(id));
    final accountToken = _accountToken;
    if (token == null && accountToken == null) {
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(
            content: Text('Ключ доступа не найден на этом устройстве.'),
          ),
        );
      }
      return;
    }
    try {
      final response = await _get(
        '/api/v1/interviews/$id/report',
        accessToken: token,
        sessionToken: token == null ? accountToken : null,
      ) as Map<String, dynamic>;
      if (!mounted) return;
      if (response['snapshot'] == null) {
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(
            content: Text(
              response['status'] == 'pending'
                  ? 'Отчёт ещё формируется.'
                  : 'Для этого интервью отчёт пока недоступен.',
            ),
          ),
        );
        return;
      }
      final raw = response['snapshot'];
      Navigator.of(context).push(
        MaterialPageRoute<void>(
          builder: (_) => ReportPage(
            snapshot: _jsonMap(raw is String ? jsonDecode(raw) : raw),
            narrative: response['narrative'] as String?,
            narrativeStatus: response['narrativeStatus'] as String?,
          ),
        ),
      );
    } catch (error) {
      if (mounted) setState(() => _error = _friendlyError(error));
    }
  }

  Widget _bubble(String title, String text, bool mine) => Align(
    alignment: mine ? Alignment.centerRight : Alignment.centerLeft,
    child: Container(
      constraints: const BoxConstraints(maxWidth: 620),
      margin: const EdgeInsets.symmetric(vertical: 7),
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(
        color: mine ? const Color(0xffe6eee3) : const Color(0xfff0e8dd),
        borderRadius: BorderRadius.circular(20),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            title,
            style: const TextStyle(fontSize: 12, fontWeight: FontWeight.bold),
          ),
          const SizedBox(height: 7),
          Text(text),
        ],
      ),
    ),
  );
  Widget _composer() => Padding(
    padding: const EdgeInsets.all(12),
    child: Card(
      child: Padding(
        padding: const EdgeInsets.all(10),
        child: Column(
          children: [
            TextField(
              controller: _answer,
              readOnly: _answerRetryPending,
              maxLines: 4,
              maxLength: 20000,
              decoration: const InputDecoration(
                hintText: 'Напишите ответ…',
                helperText:
                    'Если отправка прервалась, повтор будет безопасным.',
                border: InputBorder.none,
              ),
            ),
            Align(
              alignment: Alignment.centerRight,
              child: FilledButton.icon(
                onPressed: _busy ? null : _send,
                icon: const Icon(Icons.send),
                label: const Text('Отправить'),
              ),
            ),
          ],
        ),
      ),
    ),
  );
  Widget _errorView() => Padding(
    padding: const EdgeInsets.all(10),
    child: Text(_error!, style: const TextStyle(color: Colors.red)),
  );

  Widget _candidateOverviewCard() => Card(
    child: ListTile(
      contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 4),
      leading: CircleAvatar(
        child: Text(
          (_candidateDisplayName?.isNotEmpty ?? false)
              ? _candidateDisplayName!.characters.first.toUpperCase()
              : 'К',
        ),
      ),
      title: Text(
        _candidateDisplayName ?? 'Профиль кандидата',
        maxLines: 1,
        overflow: TextOverflow.ellipsis,
      ),
      subtitle: Text(
        _candidateEmail ?? '',
        maxLines: 1,
        overflow: TextOverflow.ellipsis,
      ),
      trailing: const Icon(Icons.chevron_right),
      onTap: _openCandidateProfile,
    ),
  );

  Widget _subscriptionCard() {
    final subscription = _subscription;
    if (subscription == null) {
      return const Padding(
        padding: EdgeInsets.only(bottom: 12),
        child: LinearProgressIndicator(),
      );
    }
    final remaining =
        (subscription['interviewsRemaining'] as num?)?.toInt() ?? 0;
    final limit = (subscription['monthlyInterviewLimit'] as num?)?.toInt() ?? 0;
    return Card(
      color: Theme.of(context).colorScheme.tertiaryContainer,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                const Icon(Icons.workspace_premium_outlined),
                const SizedBox(width: 12),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        '${subscription['planName'] ?? 'Тариф'}',
                        style: const TextStyle(fontWeight: FontWeight.w600),
                      ),
                      if (subscription['activationMode'] == 'coursework_demo')
                        const Text(
                          'Демо-тариф, без оплаты',
                          style: TextStyle(fontSize: 12),
                        ),
                    ],
                  ),
                ),
              ],
            ),
            const SizedBox(height: 12),
            Text('Осталось $remaining из $limit интервью в этом месяце'),
            const SizedBox(height: 4),
            Align(
              alignment: Alignment.centerRight,
              child: TextButton.icon(
                onPressed: _showSubscriptionPlans,
                icon: const Icon(Icons.arrow_forward_rounded, size: 18),
                label: const Text('Тарифы'),
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _demoBanner() => Container(
    padding: const EdgeInsets.all(12),
    decoration: BoxDecoration(
      color: const Color(0xfffff2d8),
      borderRadius: BorderRadius.circular(12),
    ),
    child: const Text(
      'Демо-режим: оценки эвристические и не получены от Gemini.',
      style: TextStyle(color: Color(0xff714d00)),
    ),
  );
  String _label(String s) => switch (s) {
    'active' => 'Интервью идёт',
    'finishing' => 'Формирую отчёт',
    'completed' => 'Интервью завершено',
    'failed' => 'Интервью остановлено',
    'abandoned' => 'Интервью прервано',
    _ => 'Интервью остановлено',
  };

  String? _failureLabel(String? reason) => switch (reason) {
    'no_answers' => 'В интервью не было ответов.',
    'generation_failed' => 'Не удалось подготовить вопрос. Попробуйте ещё раз.',
    'routing_failed' =>
      'Не удалось обработать ответ. Попробуйте новое интервью.',
    'finalize_exhausted' => 'Не удалось завершить обработку результатов.',
    null || '' => null,
    _ => 'Причина остановки: $reason',
  };

  Map<String, dynamic> _jsonMap(dynamic value) =>
      value is Map ? Map<String, dynamic>.from(value) : <String, dynamic>{};

  List<Map<String, dynamic>> _jsonList(dynamic value) => value is List
      ? value.whereType<Map>().map(Map<String, dynamic>.from).toList()
      : <Map<String, dynamic>>[];

  Future<void> _showReport() async {
    if (_reportLoading) return;
    setState(() => _reportLoading = true);
    try {
      final interviewId = _interviewId;
      if (interviewId == null) return;
      final accessToken = await _currentAccessToken();
      if (accessToken == null) {
        throw StateError('Ключ доступа интервью не найден');
      }
      var r = await _get(
        '/api/v1/interviews/$interviewId/report',
        accessToken: accessToken,
      ) as Map<String, dynamic>;
      if (!mounted) return;
      if (r['status'] == 'pending' || r['snapshot'] == null) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(
            content: Text('Отчёт формируется. Подождите немного…'),
          ),
        );
        for (var attempt = 0; attempt < 10; attempt++) {
          await Future<void>.delayed(const Duration(seconds: 2));
          if (!mounted || _interviewId != interviewId) return;
          r = await _get(
            '/api/v1/interviews/$interviewId/report',
            accessToken: accessToken,
          ) as Map<String, dynamic>;
          if (r['status'] != 'pending' && r['snapshot'] != null) break;
        }
        if (!mounted) return;
        if (r['status'] == 'pending' || r['snapshot'] == null) {
          ScaffoldMessenger.of(context).showSnackBar(
            const SnackBar(
              content: Text('Отчёт ещё готовится. Откройте его чуть позже.'),
            ),
          );
          return;
        }
      }
      if (!mounted) return;
      final rawSnapshot = r['snapshot'];
      final snapshot = _jsonMap(
        rawSnapshot is String ? jsonDecode(rawSnapshot) : rawSnapshot,
      );
      Navigator.of(context).push(
        MaterialPageRoute<void>(
          builder: (_) => ReportPage(
            snapshot: snapshot,
            narrative: r['narrative'] as String?,
            narrativeStatus: r['narrativeStatus'] as String?,
            onFeedback: (kind, message) async {
              final token = _accountToken;
              if (token == null) return;
              await _post(
                '/api/v1/interviews/$interviewId/report/feedback',
                {'kind': kind, 'message': message},
                sessionToken: token,
              );
              if (mounted) {
                ScaffoldMessenger.of(context).showSnackBar(
                  const SnackBar(content: Text('Спасибо, отзыв сохранён.')),
                );
              }
            },
          ),
        ),
      );
    } catch (e) {
      setState(() => _error = _friendlyError(e));
    } finally {
      if (mounted) setState(() => _reportLoading = false);
    }
  }
}

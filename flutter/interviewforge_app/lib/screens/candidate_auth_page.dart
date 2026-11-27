import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:http/http.dart' as http;

class CandidateAuthPage extends StatefulWidget {
  const CandidateAuthPage({super.key});

  @override
  State<CandidateAuthPage> createState() => _CandidateAuthPageState();
}

class _CandidateAuthPageState extends State<CandidateAuthPage> {
  static const _apiBase = String.fromEnvironment(
    'API_BASE_URL',
    defaultValue: 'http://10.0.2.2:5181',
  );
  final _email = TextEditingController();
  final _name = TextEditingController();
  final _password = TextEditingController();
  bool _register = false;
  bool _verifyEmail = false;
  bool _forgotPassword = false;
  bool _resetPassword = false;
  final _code = TextEditingController();
  bool _busy = false;
  bool _obscure = true;
  String? _error;

  @override
  void dispose() {
    _email.dispose();
    _name.dispose();
    _password.dispose();
    _code.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    FocusScope.of(context).unfocus();
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final response = await http
          .post(
            Uri.parse(
              '$_apiBase/api/v1/auth/${_verifyEmail
                  ? 'verify-email'
                  : _forgotPassword
                  ? 'forgot-password'
                  : _resetPassword
                  ? 'reset-password'
                  : _register
                  ? 'register'
                  : 'login'}',
            ),
            headers: const {'Content-Type': 'application/json'},
            body: jsonEncode({
              'email': _email.text.trim(),
              if (_register && !_verifyEmail) 'displayName': _name.text.trim(),
              if (_verifyEmail || _resetPassword) 'code': _code.text.trim(),
              if (!_forgotPassword && (!_verifyEmail || _resetPassword))
                'password': _password.text,
              if (_resetPassword) 'newPassword': _password.text,
            }),
          )
          .timeout(const Duration(seconds: 30));
      dynamic body;
      try {
        body = jsonDecode(response.body);
      } on FormatException {
        body = null;
      }
      if (response.statusCode < 200 || response.statusCode >= 300) {
        final detail = body is Map ? body['detail'] : null;
        throw StateError(
          detail is String ? detail : 'Не удалось войти. Проверьте данные.',
        );
      }
      if (_register && !_verifyEmail) {
        if (!mounted) return;
        setState(() {
          _verifyEmail = true;
          _error = 'Код отправлен на ${_email.text.trim()}';
        });
        return;
      }
      if (_forgotPassword && !_resetPassword) {
        if (!mounted) return;
        setState(() {
          _forgotPassword = false;
          _resetPassword = true;
          _error = 'Если аккаунт найден, код отправлен на почту.';
        });
        return;
      }
      if (_resetPassword) {
        if (mounted) {
          setState(() {
            _resetPassword = false;
            _forgotPassword = false;
            _register = false;
            _verifyEmail = false;
            _error = 'Пароль обновлён. Теперь войдите.';
          });
        }
        return;
      }
      if (body is! Map || body['accessToken'] is! String) {
        throw const FormatException(
          'Сервер вернул некорректный ответ авторизации.',
        );
      }
      if (mounted) Navigator.of(context).pop(Map<String, dynamic>.from(body));
    } catch (error) {
      if (mounted) {
        setState(() {
          _error = switch (error) {
            http.ClientException() => 'Не удалось связаться с API.',
            _ => error.toString().replaceFirst('Bad state: ', ''),
          };
        });
      }
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(
      title: Text(
        _verifyEmail
            ? 'Подтверждение почты'
            : _resetPassword
            ? 'Новый пароль'
            : _forgotPassword
            ? 'Сброс пароля'
            : _register
            ? 'Создать аккаунт'
            : 'Вход',
      ),
    ),
    body: Center(
      child: SingleChildScrollView(
        padding: const EdgeInsets.all(24),
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 460),
          child: Card(
            child: Padding(
              padding: const EdgeInsets.all(24),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  Icon(
                    _register ? Icons.person_add_alt_1 : Icons.person_outline,
                    size: 42,
                  ),
                  const SizedBox(height: 12),
                  Text(
                    _verifyEmail
                        ? 'Введите код из письма'
                        : _forgotPassword
                        ? 'Восстановление доступа'
                        : _register
                        ? 'Регистрация кандидата'
                        : 'Войдите в аккаунт',
                    style: Theme.of(context).textTheme.titleLarge,
                    textAlign: TextAlign.center,
                  ),
                  const SizedBox(height: 20),
                  if (_error != null)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 12),
                      child: Text(
                        _error!,
                        style: TextStyle(
                          color: Theme.of(context).colorScheme.error,
                        ),
                      ),
                    ),
                  TextField(
                    controller: _email,
                    enabled: !_busy,
                    keyboardType: _register
                        ? TextInputType.emailAddress
                        : TextInputType.text,
                    autofillHints: _register
                        ? const [AutofillHints.email]
                        : const [AutofillHints.username],
                    decoration: InputDecoration(
                      labelText: _register ? 'Email' : 'Логин или email',
                      border: OutlineInputBorder(),
                    ),
                  ),
                  if (_register && !_verifyEmail) ...[
                    const SizedBox(height: 12),
                    TextField(
                      controller: _name,
                      enabled: !_busy,
                      textCapitalization: TextCapitalization.words,
                      autofillHints: const [AutofillHints.name],
                      decoration: const InputDecoration(
                        labelText: 'Имя',
                        border: OutlineInputBorder(),
                      ),
                    ),
                  ],
                  if (_verifyEmail || _resetPassword) ...[
                    const SizedBox(height: 12),
                    TextField(
                      controller: _code,
                      enabled: !_busy,
                      keyboardType: TextInputType.number,
                      maxLength: 6,
                      decoration: const InputDecoration(
                        labelText: 'Код из письма',
                        border: OutlineInputBorder(),
                      ),
                    ),
                  ],
                  if (_resetPassword || (!_verifyEmail && !_forgotPassword)) ...[
                    const SizedBox(height: 12),
                    TextField(
                      controller: _password,
                      enabled: !_busy,
                      obscureText: _obscure,
                      autofillHints: [
                        _register
                            ? AutofillHints.newPassword
                            : AutofillHints.password,
                      ],
                      decoration: InputDecoration(
                        labelText: _resetPassword ? 'Новый пароль' : 'Пароль',
                        helperText: _register || _resetPassword
                            ? 'Не менее 12 символов'
                            : null,
                        border: const OutlineInputBorder(),
                        suffixIcon: IconButton(
                          onPressed: () => setState(() => _obscure = !_obscure),
                          icon: Icon(
                            _obscure
                                ? Icons.visibility_outlined
                                : Icons.visibility_off_outlined,
                          ),
                        ),
                      ),
                      onSubmitted: (_) => _busy ? null : _submit(),
                    ),
                  ],
                  const SizedBox(height: 16),
                  FilledButton(
                    onPressed: _busy ? null : _submit,
                    child: Text(
                      _busy
                          ? 'Подождите…'
                          : _verifyEmail
                          ? 'Подтвердить почту'
                          : _forgotPassword
                          ? 'Отправить код'
                          : _resetPassword
                          ? 'Сохранить пароль'
                          : _register
                          ? 'Создать аккаунт'
                          : 'Войти',
                    ),
                  ),
                  if (!_register && !_verifyEmail && !_resetPassword)
                    TextButton(
                      onPressed: _busy
                          ? null
                          : () => setState(() {
                              _forgotPassword = !_forgotPassword;
                              _error = null;
                            }),
                      child: Text(
                        _forgotPassword
                            ? 'Вернуться ко входу'
                            : 'Забыли пароль?',
                      ),
                    ),
                  if (_register && _verifyEmail)
                    TextButton(
                      onPressed: _busy
                          ? null
                          : () async {
                              final response = await http.post(
                                Uri.parse(
                                  '$_apiBase/api/v1/auth/resend-verification',
                                ),
                                headers: const {
                                  'Content-Type': 'application/json',
                                },
                                body: jsonEncode({'email': _email.text.trim()}),
                              );
                              if (mounted) {
                                setState(
                                  () => _error = response.statusCode < 300
                                      ? 'Новый код отправлен.'
                                      : 'Не удалось отправить код.',
                                );
                              }
                            },
                      child: const Text('Отправить код ещё раз'),
                    ),
                  if (!_verifyEmail && !_resetPassword && !_forgotPassword)
                    TextButton(
                      onPressed: _busy
                          ? null
                          : () => setState(() {
                              _register = !_register;
                              _error = null;
                            }),
                      child: Text(
                        _register
                            ? 'Уже есть аккаунт? Войти'
                            : 'Нет аккаунта? Зарегистрироваться',
                      ),
                    ),
                ],
              ),
            ),
          ),
        ),
      ),
    ),
  );
}

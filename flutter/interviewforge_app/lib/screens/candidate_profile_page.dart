import 'package:flutter/material.dart';

class CandidateProfilePage extends StatelessWidget {
  const CandidateProfilePage({
    required this.displayName,
    required this.email,
    required this.profileCreatedAt,
    required this.interviewsCompleted,
    required this.interviews,
    required this.planName,
    required this.interviewsRemaining,
    required this.monthlyInterviewLimit,
    required this.onUpdateName,
    required this.onPlans,
    required this.onLogout,
    super.key,
  });

  final String displayName;
  final String email;
  final DateTime? profileCreatedAt;
  final int interviewsCompleted;
  final List<Map<String, dynamic>> interviews;
  final String planName;
  final int interviewsRemaining;
  final int monthlyInterviewLimit;
  final Future<bool> Function(String name) onUpdateName;
  final VoidCallback onPlans;
  final Future<void> Function() onLogout;

  String _date(DateTime? value) {
    if (value == null) return '—';
    final local = value.toLocal();
    return '${local.day.toString().padLeft(2, '0')}.${local.month.toString().padLeft(2, '0')}.${local.year}';
  }

  Future<void> _editName(BuildContext context) async {
    final controller = TextEditingController(text: displayName);
    final name = await showDialog<String>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: const Text('Изменить имя'),
        content: TextField(
          controller: controller,
          autofocus: true,
          maxLength: 120,
          textCapitalization: TextCapitalization.words,
          decoration: const InputDecoration(labelText: 'Имя'),
          onSubmitted: (value) => Navigator.pop(dialogContext, value.trim()),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(dialogContext),
            child: const Text('Отмена'),
          ),
          FilledButton(
            onPressed: () =>
                Navigator.pop(dialogContext, controller.text.trim()),
            child: const Text('Сохранить'),
          ),
        ],
      ),
    );
    controller.dispose();
    if (name == null || name.trim().length < 2 || !context.mounted) return;
    final updated = await onUpdateName(name.trim());
    if (!context.mounted) return;
    if (updated) {
      Navigator.of(context).pop();
    } else {
      ScaffoldMessenger.of(context).showSnackBar(
        const SnackBar(
          content: Text('Не удалось сохранить имя. Попробуйте ещё раз.'),
        ),
      );
    }
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(title: const Text('Мой профиль')),
    body: SafeArea(
      child: ListView(
        padding: const EdgeInsets.all(20),
        children: [
          Center(
            child: CircleAvatar(
              radius: 38,
              child: Text(
                displayName.isEmpty
                    ? '?'
                    : displayName.characters.first.toUpperCase(),
                style: Theme.of(context).textTheme.headlineMedium,
              ),
            ),
          ),
          const SizedBox(height: 12),
          Text(
            displayName,
            textAlign: TextAlign.center,
            style: Theme.of(context).textTheme.headlineSmall,
          ),
          Text(
            email,
            textAlign: TextAlign.center,
            style: Theme.of(context).textTheme.bodyMedium,
          ),
          const SizedBox(height: 20),
          Card(
            child: Column(
              children: [
                ListTile(
                  leading: const Icon(Icons.person_outline),
                  title: const Text('Имя в профиле'),
                  subtitle: Text(displayName),
                  trailing: const Icon(Icons.edit_outlined),
                  onTap: () => _editName(context),
                ),
                const Divider(height: 1),
                ListTile(
                  leading: const Icon(Icons.alternate_email),
                  title: const Text('Email'),
                  subtitle: Text(email),
                ),
                const Divider(height: 1),
                ListTile(
                  leading: const Icon(Icons.calendar_today_outlined),
                  title: const Text('Аккаунт создан'),
                  subtitle: Text(_date(profileCreatedAt)),
                ),
                const Divider(height: 1),
                ListTile(
                  leading: const Icon(Icons.history),
                  title: const Text('Интервью в аккаунте'),
                  trailing: Text('$interviewsCompleted'),
                ),
              ],
            ),
          ),
          const SizedBox(height: 12),
          Card(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text('История интервью', style: Theme.of(context).textTheme.titleMedium),
                  if (interviews.isEmpty)
                    const Padding(
                      padding: EdgeInsets.only(top: 10),
                      child: Text('Пока нет сохранённых интервью.'),
                    ),
                  for (final item in interviews.take(10))
                    ListTile(
                      contentPadding: EdgeInsets.zero,
                      leading: const Icon(Icons.history),
                      title: Text('${item['profile'] ?? 'Интервью'}'),
                      subtitle: Text(
                        '${_date(DateTime.tryParse(item['createdAt']?.toString() ?? ''))} · ${_status(item['status']?.toString())}',
                      ),
                    ),
                ],
              ),
            ),
          ),
          const SizedBox(height: 12),
          Card(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    'Подписка',
                    style: Theme.of(context).textTheme.titleMedium,
                  ),
                  const SizedBox(height: 8),
                  Text(
                    '$planName · осталось $interviewsRemaining из $monthlyInterviewLimit интервью в этом месяце',
                  ),
                  const SizedBox(height: 12),
                  OutlinedButton.icon(
                    onPressed: onPlans,
                    icon: const Icon(Icons.workspace_premium_outlined),
                    label: const Text('Посмотреть тарифы'),
                  ),
                  const Text(
                    'Тарифы в учебной версии активируются демонстрационно, без оплаты.',
                    style: TextStyle(fontSize: 12),
                  ),
                ],
              ),
            ),
          ),
          const SizedBox(height: 16),
          OutlinedButton.icon(
            onPressed: () async {
              await onLogout();
              if (context.mounted) Navigator.of(context).pop();
            },
            icon: const Icon(Icons.logout),
            label: const Text('Выйти из аккаунта'),
          ),
        ],
      ),
    ),
  );

  String _status(String? value) => switch (value) {
    'completed' => 'Завершено',
    'active' => 'В процессе',
    'finishing' => 'Формируется отчёт',
    'failed' => 'Ошибка',
    _ => 'Неизвестно',
  };
}

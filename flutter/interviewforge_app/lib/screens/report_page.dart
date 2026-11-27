import 'package:flutter/material.dart';

class ReportPage extends StatelessWidget {
  const ReportPage({
    required this.snapshot,
    required this.narrative,
    required this.narrativeStatus,
    this.onFeedback,
    super.key,
  });

  final Map<String, dynamic> snapshot;
  final String? narrative;
  final String? narrativeStatus;
  final Future<void> Function(String kind, String message)? onFeedback;

  Map<String, dynamic> _map(dynamic value) =>
      value is Map ? Map<String, dynamic>.from(value) : <String, dynamic>{};

  List<Map<String, dynamic>> _list(dynamic value) => value is List
      ? value.whereType<Map>().map(Map<String, dynamic>.from).toList()
      : <Map<String, dynamic>>[];

  String _verdict(String? code) => switch (code) {
    'confirmed' => 'Уровень подтверждён',
    'not_confirmed_gaps' => 'Есть критичные пробелы',
    'inconclusive' => 'Нужно больше данных',
    'no_level_verdict' => 'Недостаточно ответов для оценки',
    _ => 'Результат готов',
  };

  String _gradeLabel(String? grade) => switch (grade) {
    'Junior' => 'Junior',
    'Middle' => 'Middle',
    'Senior' => 'Senior',
    _ => grade ?? 'не указан',
  };

  String _sampleAnswer(
    Map<String, dynamic> item,
    List<String> technologies,
    String language,
  ) {
    final statement = '${item['statement'] ?? ''}'.trim();
    final stack = technologies.isEmpty
        ? (language == 'en' ? 'the selected stack' : 'выбранный стек')
        : technologies.join(', ');
    if (language == 'en') {
      return 'A strong answer should explain the context and constraints, then describe a concrete decision using $stack. Walk through the implementation, alternatives and trade-offs, and finish with how you verified the result (tests, metrics, or production behavior). Address this criterion: $statement. Replace this outline with your own real example; do not claim experience you do not have.';
    }
    return 'Сильный ответ раскрывает контекст и ограничения, затем описывает конкретное решение с использованием стека $stack. Объясните ход реализации, рассмотренные альтернативы и компромиссы, а в конце — как проверили результат (тестами, метриками или поведением в работе). В ответе важно раскрыть критерий: $statement. Замените этот план своим реальным примером и не приписывайте себе чужой опыт.';
  }

  String _verdictDetail(String? code) => switch (code) {
    'confirmed' =>
      'Ответы подтвердили необходимый уровень по ключевым критериям.',
    'not_confirmed_gaps' =>
      'Посмотрите, какие критичные компетенции стоит усилить.',
    'inconclusive' =>
      'Интервью не дало достаточно свидетельств для уверенного вывода.',
    'no_level_verdict' => 'Для итоговой оценки не хватило ответов на вопросы.',
    _ => 'Ниже собраны результаты и комментарий по интервью.',
  };

  (String, Color, IconData) _competencyPresentation(
    String? status,
    ColorScheme colors,
  ) => switch (status) {
    'confirmed' => ('Подтверждена', colors.primary, Icons.check_circle_outline),
    'gap' => ('Есть пробел', colors.error, Icons.warning_amber_rounded),
    'insufficient_data' => ('Мало данных', colors.tertiary, Icons.help_outline),
    _ => ('Не определено', colors.outline, Icons.remove_circle_outline),
  };

  String _dimension(String? dimension) => switch (dimension) {
    'K' => 'Знания',
    'P' => 'Практика',
    'E' => 'Инженерные навыки',
    'A' => 'Аргументация',
    _ => dimension ?? 'Измерение',
  };

  Widget _section(BuildContext context, String title, Widget child) => Card(
    elevation: 0,
    margin: const EdgeInsets.only(bottom: 14),
    shape: RoundedRectangleBorder(
      borderRadius: BorderRadius.circular(20),
      side: BorderSide(
        color: Theme.of(context).colorScheme.outlineVariant
            .withValues(alpha: .7),
      ),
    ),
    child: Padding(
      padding: const EdgeInsets.all(20),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(title, style: Theme.of(context).textTheme.titleMedium),
          const SizedBox(height: 14),
          child,
        ],
      ),
    ),
  );

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    final readiness = _map(snapshot['grade_readiness']);
    final interview = _map(snapshot['interview']);
    final technologies = interview['technologies'] is List
        ? (interview['technologies'] as List).whereType<String>().toList()
        : <String>[];
    final coverage = _map(snapshot['coverage']);
    final competencies = _list(readiness['critical_competencies']);
    final scores = _list(snapshot['scores']);
    final evidence = _list(snapshot['evidence']);
    final confidence = _list(snapshot['confidence']);
    final unavailable = _list(snapshot['unavailable_evaluations']);
    final gaps = _list(snapshot['gaps']);
    final unchecked = _list(snapshot['unchecked_criteria']);
    final factualErrors = _list(snapshot['factual_errors']);
    final verdict =
        (readiness['level_verdict'] ?? readiness['verdict']) as String?;
    final required = coverage['required'] is num
        ? (coverage['required'] as num).toInt()
        : 0;
    final covered = coverage['final_covered'] is num
        ? (coverage['final_covered'] as num).toInt()
        : 0;
    final progress = required == 0 ? 0.0 : (covered / required).clamp(0.0, 1.0);
    final narrativeText = narrativeStatus == 'ready' && narrative != null
        ? narrative!
        : narrativeStatus == 'pending'
        ? 'Текстовый комментарий ещё формируется. Числовые оценки уже доступны.'
        : 'Не удалось сформировать текстовый комментарий. Числовые результаты сохранены.';

    return Scaffold(
      backgroundColor: colors.surfaceContainerLowest,
      appBar: AppBar(
        title: const Text('Отчёт по интервью'),
        backgroundColor: colors.surfaceContainerLowest,
      ),
      body: SafeArea(
        child: Center(
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 720),
            child: ListView(
              padding: const EdgeInsets.fromLTRB(18, 16, 18, 36),
              children: [
                Card(
                  elevation: 0,
                  shape: RoundedRectangleBorder(
                    borderRadius: BorderRadius.circular(24),
                  ),
                  color: colors.primaryContainer,
                  margin: const EdgeInsets.only(bottom: 16),
                  child: Padding(
                    padding: const EdgeInsets.all(24),
                    child: Row(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Icon(Icons.insights_rounded, color: colors.primary),
                        const SizedBox(width: 14),
                        Expanded(
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              Text(
                                'ИТОГ ИНТЕРВЬЮ',
                                style: Theme.of(context).textTheme.labelLarge
                                    ?.copyWith(
                                      letterSpacing: 1.1,
                                      fontWeight: FontWeight.w700,
                                    ),
                              ),
                              const SizedBox(height: 6),
                              Text(
                                _verdict(verdict),
                                style: Theme.of(context).textTheme.titleLarge,
                                softWrap: true,
                              ),
                              const SizedBox(height: 8),
                              Text(
                                _verdictDetail(verdict),
                                style: Theme.of(context).textTheme.bodyMedium,
                                softWrap: true,
                              ),
                            ],
                          ),
                        ),
                      ],
                    ),
                  ),
                ),
                _section(
                  context,
                  'Параметры собеседования',
                  Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        'Грейд: ${_gradeLabel(interview['declared_level'] as String?)}',
                      ),
                      const SizedBox(height: 6),
                      Text(
                        'Язык вопросов: ${interview['interview_language'] == 'en' ? 'English' : 'Русский'}',
                      ),
                      const SizedBox(height: 6),
                      Text(
                        'Тип: ${interview['question_type'] == 'theory' ? 'Теория' : 'Практика'} · Формат: ${switch (interview['mode']) { 'quick' => 'Разминка', 'mock' => 'Полная симуляция', _ => 'Обычное интервью' }}',
                      ),
                      if (technologies.isNotEmpty) ...[
                        const SizedBox(height: 8),
                        Wrap(
                          spacing: 6,
                          runSpacing: 4,
                          children: technologies
                              .map(
                                (technology) => Chip(label: Text(technology)),
                              )
                              .toList(),
                        ),
                      ],
                    ],
                  ),
                ),
                _section(
                  context,
                  'Покрытие целей',
                  Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      Row(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Expanded(
                            child: Text(
                              '$covered из $required критериев',
                              style: Theme.of(context).textTheme.titleSmall,
                            ),
                          ),
                          Text('${(progress * 100).round()}%'),
                        ],
                      ),
                      const SizedBox(height: 12),
                      ClipRRect(
                        borderRadius: BorderRadius.circular(8),
                        child: LinearProgressIndicator(
                          value: progress,
                          minHeight: 9,
                        ),
                      ),
                      if (coverage['partial_plan'] == true) ...[
                        const SizedBox(height: 12),
                        Text(
                          'План интервью был сокращён по лимиту ходов.',
                          style: Theme.of(context).textTheme.bodySmall,
                        ),
                      ],
                    ],
                  ),
                ),
                if (competencies.isNotEmpty)
                  _section(
                    context,
                    'Критичные компетенции',
                    Column(
                      children: [
                        for (
                          var index = 0;
                          index < competencies.length;
                          index++
                        )
                          _competencyTile(context, competencies[index], index),
                      ],
                    ),
                  ),
                if (scores.isNotEmpty)
                  _section(
                    context,
                    'Оценки по измерениям',
                    Column(
                      children: [
                        for (final item in scores) _scoreTile(context, item),
                      ],
                    ),
                  ),
                if (confidence.isNotEmpty)
                  _section(
                    context,
                    'Надёжность данных',
                    Column(
                      children: [
                        for (final item in confidence)
                          _confidenceTile(context, item),
                      ],
                    ),
                  ),
                if (gaps.isNotEmpty || unchecked.isNotEmpty)
                  _section(
                    context,
                    'Критерии без полного покрытия',
                    Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        for (final item in unchecked)
                          Padding(
                            padding: const EdgeInsets.only(bottom: 10),
                            child: Text(
                              '• ${item['statement'] ?? 'Критерий без текста'} — обязательный критерий не был проверен',
                              softWrap: true,
                            ),
                          ),
                        for (final item in gaps)
                          Padding(
                            padding: const EdgeInsets.only(bottom: 10),
                            child: Text(
                              '• ${item['statement'] ?? 'Критерий'} — ${_coverageLabel(item['status'] as String?)}',
                              softWrap: true,
                            ),
                          ),
                      ],
                    ),
                  ),
                if (factualErrors.isNotEmpty)
                  _section(
                    context,
                    'Замеченные фактические ошибки',
                    Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        for (final item in factualErrors)
                          ListTile(
                            contentPadding: EdgeInsets.zero,
                            leading: Icon(
                              Icons.report_gmailerrorred_outlined,
                              color: colors.error,
                            ),
                            title: Text(
                              '${item['description'] ?? 'Ошибка'}',
                              softWrap: true,
                            ),
                            subtitle: Text(
                              'Серьёзность: ${item['severity'] ?? 'не указана'}',
                            ),
                          ),
                      ],
                    ),
                  ),
                if (unavailable.isNotEmpty)
                  _section(
                    context,
                    'Необработанные ответы',
                    Text(
                      'Не удалось оценить ответов: ${unavailable.length}. Эти ответы не вошли в числовые результаты.',
                      softWrap: true,
                    ),
                  ),
                if (evidence.isNotEmpty)
                  _section(
                    context,
                    'Свидетельства по ответам',
                    Column(
                      children: [
                        for (final item in evidence)
                          _evidenceTile(context, item),
                      ],
                    ),
                  ),
                _section(
                  context,
                  'Комментарий',
                  Text(
                    narrativeText,
                    style: Theme.of(context).textTheme.bodyLarge,
                    softWrap: true,
                  ),
                ),
                if (onFeedback != null)
                  _section(
                    context,
                    'Обратная связь',
                    Column(
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        const Text('Насколько отчёт отражает ваши ответы?'),
                        const SizedBox(height: 8),
                        Wrap(
                          spacing: 8,
                          children: [
                            OutlinedButton(
                              onPressed: () => onFeedback!('accurate', ''),
                              child: const Text('Всё верно'),
                            ),
                            OutlinedButton(
                              onPressed: () async {
                                final message = TextEditingController();
                                final text = await showDialog<String>(
                                  context: context,
                                  builder: (dialogContext) => AlertDialog(
                                    title: const Text('Сообщить о неточности'),
                                    content: TextField(
                                      controller: message,
                                      maxLength: 2000,
                                      maxLines: 4,
                                      decoration: const InputDecoration(
                                        labelText: 'Что стоит проверить?',
                                      ),
                                    ),
                                    actions: [
                                      TextButton(
                                        onPressed: () => Navigator.pop(dialogContext),
                                        child: const Text('Отмена'),
                                      ),
                                      FilledButton(
                                        onPressed: () => Navigator.pop(dialogContext, message.text.trim()),
                                        child: const Text('Отправить'),
                                      ),
                                    ],
                                  ),
                                );
                                message.dispose();
                                if (text != null) await onFeedback!('inaccurate', text);
                              },
                              child: const Text('Есть неточность'),
                            ),
                          ],
                        ),
                      ],
                    ),
                  ),
              ],
            ),
          ),
        ),
      ),
    );
  }

  String _coverageLabel(String? status) => switch (status) {
    'not_revealed' => 'не проявлен',
    'partial' => 'проявлен частично',
    'covered' => 'покрыт',
    _ => status ?? 'не определено',
  };

  Widget _confidenceTile(BuildContext context, Map<String, dynamic> item) {
    final tasks = item['tasks'] ?? 0;
    final sessions = item['sessions'] ?? 0;
    final modes = item['modes'] ?? 0;
    return ListTile(
      contentPadding: EdgeInsets.zero,
      leading: const Icon(Icons.fact_check_outlined),
      title: Text('Уровень ${item['level'] ?? '—'}'),
      subtitle: Text('Заданий: $tasks · интервью: $sessions · режимов: $modes'),
    );
  }

  Widget _evidenceTile(BuildContext context, Map<String, dynamic> item) {
    final fragments = item['fragments'] is List
        ? (item['fragments'] as List).whereType<String>().toList()
        : <String>[];
    final errors = _list(item['factual_errors']);
    return ExpansionTile(
      tilePadding: EdgeInsets.zero,
      title: Text(
        'Ход ${item['turn_seq'] ?? '—'} · ${_coverageLabel(item['status'] as String?)}',
      ),
      subtitle: Text(
        '${item['statement'] ?? 'Критерий'}',
        maxLines: 2,
        overflow: TextOverflow.ellipsis,
      ),
      childrenPadding: const EdgeInsets.only(bottom: 14),
      children: [
        if (item['question'] != null)
          _detailText(context, 'Вопрос', '${item['question']}'),
        _sampleAnswerTile(
          context,
          _sampleAnswer(
            item,
            (snapshot['interview'] is Map &&
                    (snapshot['interview'] as Map)['technologies'] is List)
                ? ((snapshot['interview'] as Map)['technologies'] as List)
                      .whereType<String>()
                      .toList()
                : const <String>[],
            _map(snapshot['interview'])['interview_language'] == 'en'
                ? 'en'
                : 'ru',
          ),
        ),
        if (item['explanation'] != null)
          _detailText(context, 'Пояснение оценки', '${item['explanation']}'),
        if (fragments.isNotEmpty)
          _detailText(context, 'Фрагменты ответа', fragments.join('\n\n')),
        if (item['s_raw'] is num || item['s_eff'] is num)
          _detailText(
            context,
            'Оценка',
            'Сырая: ${item['s_raw'] ?? '—'} · с поправками: ${item['s_eff'] ?? '—'}',
          ),
        for (final error in errors)
          _detailText(
            context,
            'Фактическая ошибка · ${error['severity'] ?? ''}',
            '${error['description'] ?? ''}',
          ),
      ],
    );
  }

  Widget _sampleAnswerTile(BuildContext context, String answer) => Container(
    margin: const EdgeInsets.only(top: 14),
    decoration: BoxDecoration(
      color: Theme.of(context).colorScheme.secondaryContainer
          .withValues(alpha: .48),
      borderRadius: BorderRadius.circular(16),
      border: Border.all(color: Theme.of(context).colorScheme.outlineVariant),
    ),
    child: ExpansionTile(
      leading: const Icon(Icons.lightbulb_outline_rounded),
      title: const Text('Пример сильного ответа'),
      subtitle: const Text(
        'Структура для обучения · адаптируйте под свой опыт',
      ),
      childrenPadding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
      children: [
        Align(
          alignment: Alignment.centerLeft,
          child: Text(answer, softWrap: true),
        ),
      ],
    ),
  );

  Widget _detailText(BuildContext context, String label, String value) =>
      Padding(
        padding: const EdgeInsets.only(top: 8),
        child: Align(
          alignment: Alignment.centerLeft,
          child: Text(
            '$label\n$value',
            softWrap: true,
            style: Theme.of(context).textTheme.bodyMedium,
          ),
        ),
      );

  Widget _competencyTile(
    BuildContext context,
    Map<String, dynamic> item,
    int index,
  ) {
    final colors = Theme.of(context).colorScheme;
    final (label, color, icon) = _competencyPresentation(
      item['status'] as String?,
      colors,
    );
    return Padding(
      padding: EdgeInsets.only(bottom: index == 0 ? 0 : 12),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Icon(icon, size: 20, color: color),
          const SizedBox(width: 10),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  '${item['name'] ?? 'Компетенция'}',
                  style: Theme.of(context).textTheme.bodyLarge,
                  softWrap: true,
                ),
                const SizedBox(height: 3),
                Text(label, style: Theme.of(context).textTheme.bodySmall),
              ],
            ),
          ),
        ],
      ),
    );
  }

  Widget _scoreTile(BuildContext context, Map<String, dynamic> item) {
    final gradeValue = item['score'] ?? item['grade'];
    final grade = gradeValue is num
        ? gradeValue.toDouble().clamp(0.0, 5.0)
        : 0.0;
    return Padding(
      padding: const EdgeInsets.only(bottom: 18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Expanded(
                child: Text(
                  '${_dimension(item['dimension'] as String?)} · ${item['level'] ?? ''}',
                  style: Theme.of(context).textTheme.titleSmall,
                  softWrap: true,
                ),
              ),
              const SizedBox(width: 12),
              Text(
                gradeValue is num
                    ? '${gradeValue.toStringAsFixed(1)} / 5'
                    : '— / 5',
                style: Theme.of(context).textTheme.titleSmall,
              ),
            ],
          ),
          const SizedBox(height: 6),
          Text(
            '${item['criteria'] ?? 0} критериев',
            style: Theme.of(context).textTheme.bodySmall,
          ),
          const SizedBox(height: 10),
          ClipRRect(
            borderRadius: BorderRadius.circular(8),
            child: LinearProgressIndicator(value: grade / 5, minHeight: 7),
          ),
        ],
      ),
    );
  }
}

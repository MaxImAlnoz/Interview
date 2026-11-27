# InterviewForge v1.3 — патч к v1.2 (решения по ревью)

Применять поверх v1.2. Формат: раздел v1.2 → что заменить/добавить.

## Критичные

**P1. Dead-letter `route_answer` (§12.2) — заменить.**
Одна транзакция: lock interview → lock turn → если интервью не `active` или `routing_skipped` → no-op + `handled_at` → иначе: ход `completed`, `routing_covered=false`, затем вызвать ту же функцию `decideNextStep()`, что и успешный route (детерминированно: первый допустимый кандидат; если кандидатов нет или лимит ходов — `enterFinishing`). Для остановки по сбою маршрутизации — новая причина `routing_failed` (добавить в `finish_reason`). Всегда `handled_at`.

**P2. Новый §7.8 «route_answer» (вернуть из v1.1).**
1. Короткая tx: проверить `active`, ход `routing`, `routing_skipped=false`.
2. AI-вызов `RoutingAssessment` вне tx (валидация структуры).
3. Новая tx: lock interview → lock turn → проверка lease и актуальности → сохранить `routing_assessment`, обновить `routing_covered` → ход `completed` → `decideNextStep()`:
   - есть что спрашивать и лимит не исчерпан → создать ход `generating` + `generate_turn`;
   - иначе `enterFinishing(coverage_reached | max_turns)`.
4. Job `succeeded` в той же tx. Порядок «сначала `completed` у текущего хода, потом создание нового» снимает конфликт с §4.1 п.3.

**P3. Просроченный `running` (§11.4) — добавить.**
При захвате задания с `status='running' AND locked_until < now()` Worker в той же tx делает `attempts = attempts + 1`; если `attempts >= max_attempts` → `dead` (+ dead-letter handler), иначе захват как обычно. Падение процесса считается неуспешной попыткой.

**P4. `enterFinishing` (§7.5).**
- Это функция **внутри транзакции вызывающего** (своих транзакций не открывает), lock interview берёт повторно (идемпотентно).
- Шаг 9: для ходов с принятым ответом и не `completed` → `status='completed'`, `routing_skipped=true` одновременно. Reconciler не ищет `route_answer` для `completed`.

**P5. `finishing → failed` (§3.1, §11.9).**
- Добавить переход `finishing → failed`.
- При `enterFinishing`/финализации, если принятых ответов 0 → интервью сразу `failed` (`failure_reason='no_answers'`), отчёт не создаётся.
- «Достаточно ответов» = **≥ 1** принятый содержательный ответ; <3 — отчёт без вывода об уровне (§15.2).
- После исчерпания recovery `finalize` (3 цикла) → `failed` (`failure_reason='finalize_exhausted'`) + alert, событие `interview.failed`. Добавить колонку `background_job.recovery_count`.
- При `failed` висящие `route_answer`/`evaluate_answer` становятся no-op (проверка статуса интервью).

**P6. `n_group` (§9.4).** Считать **в пределах одного интервью**: группа `(competency_id, dimension, level)` по `turn_criterion` ходов с принятым ответом. Не зависит от истории профиля и порядка финализации параллельных интервью.

## Средние

**P7. Кандидаты (§5.2).** Три пула:
- `new`: критерий не покрыт;
- `follow_up`: критерий текущего хода, покрыт, `followups_used < 2`;
- ступень 4: слабые критерии прошлых интервью (читается из кэша), даже если покрыты в прошлой сессии (в текущей — не покрыт).

**P8. Создание интервью (вернуть v1.1 §4).** Транзакция `POST /interviews`: проверка профиля → `interview(active)` + `profile_snapshot` + `config_snapshot` + цели покрытия → `last_activity_at` → первый ход `generating` + `generate_turn` → событие. Идемпотентность по `UNIQUE(profile_id, client_request_id)`. **Проверка реализуемости:** сумма обязательных критериев (критичная = 3, некритичная = 1) ≤ `max_turns − reserve(2)`; иначе цели урезаются по приоритету ступеней, а `config_snapshot.coverage_partial=true`.

**P9. Генерация (§4.2).** Шаг 6 дополнить: повторная валидация, что выбранный критерий/действие всё ещё допустимы по актуальному покрытию; иначе результат не применяется, задание no-op и ход перегенерируется (новый кандидат-набор, без увеличения `attempts`).

**P10. `evaluate_answer` (§6.2, §11.8).** **Одно задание на ответ**, `dedupe_key = evaluate:{answer_id}`; внутри оцениваются все критерии хода, строки `evaluation_result` по `(answer_id, criterion_id)`. Готовность (§10.2) = задание ответа `succeeded` либо `dead` + `handled_at`.

**P11. Блокировки (§2.4).** Порядок: interview → turn/answer → **background_job** → строки кэша. Захват задания — отдельная короткая tx с `SKIP LOCKED`, других блокировок не берёт.

**P12. Баллы (§8.4, §9).** Штраф применяется **на уровне критерия**: `s_eff = max(0, s − min(0.15·major + 0.05·minor, 0.30))`. В `evidence_event` хранятся `s_raw` и `s_eff`; Beta (α/β) и `S` группы используют `s_eff`. Отчёт: `score = round(1 + 4·S)`, где `S` — взвешенное среднее `s_eff`; Beta даёт только уровень уверенности и подтверждение уровня.

**P13. Grade Readiness (§15.2).** «Недостаточно данных» по критичной компетенции = менее 2 оценённых критериев целевого уровня. До фиксации порога 0.65 — симуляция Beta на Golden Set; параметр конфигурируемый.

**P14. SSE (§14.4).** `turn.restarted` отправляется только при смене попытки задания (новый `lease_token`), не при перезагрузке страницы. После перезагрузки клиент получает snapshot (`generating`) и ждёт `message.completed`.

## Мелочи

- `UNIQUE(interview_id, client_message_id)` для ответов.
- Нормализация текста для сравнения: `trim`, `\r\n→\n`, схлопывание подряд идущих пробелов.
- В §6.2 добавить шаг: событие `answer.accepted` (через `last_event_seq`).
- §11.7: «dead восстанавливается только Reconciler» (по `handled_at IS NULL` и лимиту).
- §12.1: развилка: fallback доступен → сохранить вопрос в существующий ход → `awaiting_answer`; иначе ход `failed` → `enterFinishing(generation_failed)` (или `failed`, если ответов 0).
- Idle timeout считать только в состоянии `awaiting_answer` от `last_activity_at`.
- Вернуть раздел про `ai_request_log` (поля из v1.1 §15, `purpose` включает `report`).

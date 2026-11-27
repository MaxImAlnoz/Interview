-- Смоук-тест ограничений схемы. Каждый блок ожидает ошибку (ok) или успех.
\set ON_ERROR_STOP off
\set ON_ERROR_ROLLBACK on
BEGIN;
INSERT INTO test_profile(id,name,role,target_level) VALUES ('00000000-0000-0000-0000-000000000001','p','dev','Middle');
INSERT INTO interview(id,profile_id,client_request_id,profile_snapshot,config_snapshot)
 VALUES ('00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-0000000000c1','{}','{}');

\echo '1. первый открытый ход: ожидается OK'
INSERT INTO turn(id,interview_id,seq,status) VALUES ('00000000-0000-0000-0000-0000000000b1','00000000-0000-0000-0000-0000000000a1',1,'generating');
\echo '2. второй открытый ход: ожидается ОШИБКА ux_turn_one_open'
INSERT INTO turn(interview_id,seq,status) VALUES ('00000000-0000-0000-0000-0000000000a1',2,'generating');
\echo '3. дубль seq: ожидается ОШИБКА'
INSERT INTO turn(interview_id,seq,status) VALUES ('00000000-0000-0000-0000-0000000000a1',1,'failed');
\echo '4. awaiting_answer без вопроса: ожидается ОШИБКА'
UPDATE turn SET status='awaiting_answer' WHERE id='00000000-0000-0000-0000-0000000000b1';
\echo '5. awaiting_answer с вопросом: ожидается OK'
UPDATE turn SET status='awaiting_answer', question_text='q' WHERE id='00000000-0000-0000-0000-0000000000b1';
\echo '6. ответ: OK; повтор на тот же ход: ОШИБКА; тот же client_message_id: ОШИБКА'
INSERT INTO answer(id,interview_id,turn_id,client_message_id,text,text_normalized) VALUES ('00000000-0000-0000-0000-0000000000d1','00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-0000000000b1','00000000-0000-0000-0000-0000000000e1','a','a');
INSERT INTO answer(interview_id,turn_id,client_message_id,text,text_normalized) VALUES ('00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-0000000000b1','00000000-0000-0000-0000-0000000000e2','a','a');
\echo '7. finishing без finish_reason: ожидается ОШИБКА'
UPDATE interview SET status='finishing' WHERE id='00000000-0000-0000-0000-0000000000a1';
\echo '8. два задания с одним dedupe_key: вторая ОШИБКА'
INSERT INTO background_job(job_type,dedupe_key,max_attempts) VALUES ('generate_turn','k1',5);
INSERT INTO background_job(job_type,dedupe_key,max_attempts) VALUES ('generate_turn','k1',5);
\echo '9. running без locked_by: ожидается ОШИБКА'
INSERT INTO background_job(job_type,dedupe_key,max_attempts,status) VALUES ('generate_turn','k2',5,'running');
\echo '10. attempts > max_attempts: ожидается ОШИБКА'
INSERT INTO background_job(job_type,dedupe_key,max_attempts,attempts) VALUES ('generate_turn','k3',3,4);
ROLLBACK;

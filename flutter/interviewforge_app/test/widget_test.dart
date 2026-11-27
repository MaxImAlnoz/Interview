import 'package:flutter_test/flutter_test.dart';
import 'package:interviewforge_app/main.dart';

void main() {
  testWidgets('shows InterviewForge start screen', (tester) async {
    await tester.pumpWidget(const InterviewForgeApp());
    expect(find.text('InterviewForge'), findsOneWidget);
    expect(find.text('Проверьте свои навыки'), findsOneWidget);
  });
}

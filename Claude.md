\## Testing \& Retry Rules

\- Never run the full test suite during iteration. Run only the single test file or test case relevant to the modified code (e.g., `pytest path/to/test\_file.py -k test\_name` or `npx vitest run path/to/file.test.ts`).

\- Only run the full test suite once right before finishing a task.

\- Retry limit: If a test command fails twice with the same error, STOP running tests, explain what is failing, and ask how to proceed instead of retrying the same approach.

\- Never run tests in watch mode.


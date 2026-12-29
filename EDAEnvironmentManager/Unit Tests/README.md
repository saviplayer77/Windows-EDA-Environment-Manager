# EDA Environment Manager – Unit Tests

This project contains the unit tests developed for the **Windows EDA Environment Manager**, a C# Windows Forms application designed to audit, manage, and maintain Electronic Design Automation (EDA) development environments.

The purpose of this test suite is to verify the behaviour of individual application components, identify potential issues, and improve overall reliability and maintainability.

## Objectives

- Verify that individual components behave as expected.
- Validate application logic under different conditions.
- Identify regressions during development and future modifications.
- Improve confidence in the application's core functionality.

## Test Coverage

The test suite covers selected application components and their associated logic, including:

- **Auditing:** Verification of environment auditing behaviour.
- **Remediation:** Testing remediation-related operations and expected outcomes.
- **Operation History:** Validation of operation records and history management.
- **Rollback:** Testing rollback-related logic and operation state updates.
- **Other Components:** Additional tests for supporting functionality where applicable.

*Test coverage reflects the components and scenarios implemented in the current test suite.*

## Technologies

- C#
- .NET 10
- [Testing framework used by the project]

## Running the Tests

Ensure the .NET 10 SDK is installed.

From the repository root, execute:

```bash
dotnet test
```

Alternatively, navigate to the test project directory and run:

```bash
dotnet test EDAEnvironmentManager.Tests.csproj
```

## Project Structure

The test project is maintained separately from the main application project to keep test code organized while allowing it to reference and verify the application's internal components.

## Notes

This test suite is intended to support development and verification of the EDA Environment Manager. Tests may be expanded as additional features are introduced and existing functionality evolves.

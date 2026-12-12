# Instructions for coding agents

Read [CONTRIBUTING.md](CONTRIBUTING.md) first: it has the build and test commands, the branch and commit rules, and the
checks CI requires. This file adds only what it doesn't say.

## Coding style

[`.editorconfig`](.editorconfig) is the source of truth for anything a formatter can check. Before you finish, run
`dotnet format src/ArturRios.Cerberus.sln`; CI fails if it would change a file.

- Always put braces `{}` around the body of every control statement (`if`, `else`, `for`, `foreach`, `while`, `do`,
  `using`, `lock`), even when the body is a single statement.
- Apply style rules to new code and to statements you are already editing. Don't reformat untouched code unless asked.

## Before you remove something an analyzer calls redundant

- Null checks on deserialized input and store results are deliberate, even where the nullable annotations say the value
  can't be null.
- Keep `(object)(int)SomeEnum.Value` in `new NpgsqlParameter(name, value)`. Without the cast, a constant 0 binds to the
  `NpgsqlDbType` overload.
- Properties on private row types that look unused are filled by EF Core from raw SQL.

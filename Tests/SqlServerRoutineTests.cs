using Navifox.Core;
using Navifox.Core.Models;
using Xunit;

namespace Navifox.Tests;

/// <summary>Stored procedure di SQL Server: analisi per i suggerimenti, salvataggio ed esecuzione.</summary>
public sealed class SqlServerRoutineTests
{
    private static readonly DatabaseObjectInfo Procedure = new("usp_x", "PROCEDURE");

    private static (string Text, int Offset) Caret(string marked) => (marked.Replace("|", ""), marked.IndexOf('|'));

    [Theory]
    [InlineData("CREATE OR ALTER PROCEDURE [dbo].[usp_insertBacheca]\n  @nome |\nAS\nBEGIN\n  SELECT 1;\nEND", true)]
    [InlineData("CREATE PROC p @a INT = 1, @b AS |", true)]
    [InlineData("CREATE FUNCTION f (@a |", true)]
    [InlineData("CREATE FUNCTION f (@a INT) RETURNS |", true)]
    [InlineData("CREATE PROC p AS DECLARE @x |", true)]
    [InlineData("DECLARE @x DECIMAL(10,2) = (SELECT 1), @y |", true)]
    [InlineData("SELECT CAST(a AS |", true)]
    [InlineData("SELECT CONVERT(|", true)]
    [InlineData("CREATE TABLE [dbo].[t] (id INT, [nome utente] |", true)]
    [InlineData("DECLARE @t TABLE (id |", true)]
    [InlineData("SELECT a AS |", false)]
    [InlineData("CREATE PROC p @a INT AS SELECT @a |", false)]
    [InlineData("DECLARE @x INT; SET @x |", false)]
    [InlineData("EXEC p @a |", false)]
    [InlineData("-- DECLARE @x |", false)]
    [InlineData("CREATE TABLE t (id INT, PRIMARY |", false)]
    public void RecognizesWhereATypeIsExpected(string marked, bool expected)
    {
        var (text, offset) = Caret(marked);
        Assert.Equal(expected, TSqlAnalyzer.IsTypePosition(text, offset));
    }

    [Fact]
    public void ListsParametersAndVariablesOfTheCurrentBatchOnly()
    {
        var (text, offset) = Caret("DECLARE @altro INT\nGO\nCREATE PROC p @id INT, @nome NVARCHAR(50) = N'@finto INT' OUTPUT AS\nBEGIN\n  DECLARE @a DECIMAL(10,2) = (SELECT 1), @b dbo.Tipo;\n  -- DECLARE @no INT\n  SELECT |\nEND");
        Assert.Equal(["@id INT", "@nome NVARCHAR(50)", "@a DECIMAL(10,2)", "@b dbo.Tipo"],
            TSqlAnalyzer.Variables(text, offset).Select(v => $"{v.Name} {v.Type}"));
    }

    [Theory]
    [InlineData("CREATE PROC p |", true)]
    [InlineData("CREATE PROC p @a INT, |", true)]
    [InlineData("DECLARE |", true)]
    [InlineData("DECLARE @a INT = |", false)]
    [InlineData("CREATE PROC p @a INT AS SELECT |", false)]
    public void RecognizesNewVariableNames(string marked, bool expected)
    {
        var (text, offset) = Caret(marked);
        Assert.Equal(expected, TSqlAnalyzer.IsDeclaring(text, offset));
    }

    [Fact]
    public void RecognizesTheCalledProcedure()
    {
        Assert.True(TSqlAnalyzer.IsRoutinePosition("EXEC dbo.", 9));
        Assert.Equal(("usp_x", true), TSqlAnalyzer.CalledRoutine("EXEC a 1\nEXEC [dbo].[usp_x] @a = 1, ", "EXEC a 1\nEXEC [dbo].[usp_x] @a = 1, ".Length));
        Assert.Equal(("usp_x", false), TSqlAnalyzer.CalledRoutine("EXEC usp_x @a = ", 16));
        Assert.Null(TSqlAnalyzer.CalledRoutine("EXEC usp_x 1 SELECT ", 20));
    }

    [Theory]
    [InlineData("DECLARE @x INT; EXEC p @x OUTPUT; SELECT @x;", 1)]
    [InlineData("IF 1 = 1 BEGIN SELECT 1; SELECT 2; END", 1)]
    [InlineData("IF 1 = 1 SELECT 1; ELSE SELECT 2;", 1)]
    [InlineData("SELECT 'DECLARE'; SELECT [BEGIN] FROM t; -- WHILE", 2)]
    [InlineData("BEGIN TRANSACTION; UPDATE t SET a = 1 WHERE b = 2; COMMIT", 3)]
    [InlineData("DECLARE @x INT; SELECT @x\nGO\nSELECT 1; SELECT 2", 3)]
    public void BatchesWithVariablesOrBlocksStayWhole(string script, int expected) =>
        Assert.Equal(expected, SqlScriptSplitter.Split(script, DatabaseKind.SqlServer).Count());

    private static SchemaObjectSavePlan Save(string definition, string? before = "CREATE PROCEDURE [dbo].[usp_x] AS SELECT 1", SchemaObjectKind kind = SchemaObjectKind.Routine, DatabaseObjectInfo? item = null) =>
        SchemaObjectSql.BuildSave(DatabaseKind.SqlServer, "dbo", kind, item ?? Procedure, before, definition);

    [Theory]
    [InlineData("CREATE PROCEDURE [dbo].[usp_x] AS SELECT 2;", "ALTER PROCEDURE [dbo].[usp_x] AS SELECT 2")]
    [InlineData("CREATE OR ALTER PROC dbo.usp_x AS SELECT 2", "ALTER PROC dbo.usp_x AS SELECT 2")]
    [InlineData("-- CREATE nota\nCREATE PROC usp_x AS SELECT 2", "-- CREATE nota\nALTER PROC [dbo].[usp_x] AS SELECT 2")]
    public void ExistingProcedureIsAlteredSoPermissionsSurvive(string definition, string expected)
    {
        var plan = Save(definition);
        Assert.Equal([expected], plan.Statements);
        Assert.Null(plan.Fallback);
    }

    [Fact]
    public void RenamedProcedureIsCreatedNextToTheOldOne() =>
        Assert.Equal(["CREATE PROCEDURE [dbo].[usp_y] AS SELECT 2"], Save("CREATE PROCEDURE [dbo].[usp_y] AS SELECT 2").Statements);

    [Fact]
    public void DefinitionLeftBehindBySpRenameStillAltersTheRealObject() =>
        Assert.Equal(["ALTER PROCEDURE [dbo].[usp_x] AS SELECT 2"],
            Save("CREATE PROCEDURE [dbo].[vecchio] AS SELECT 2", "CREATE PROCEDURE [dbo].[vecchio] AS SELECT 1").Statements);

    [Fact]
    public void ChangingFunctionTypeRecreatesItInATransaction()
    {
        var plan = Save("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT 1 AS a", "CREATE FUNCTION dbo.f() RETURNS INT AS BEGIN RETURN 1 END", item: new DatabaseObjectInfo("f", "FUNCTION"));
        Assert.True(plan.Atomic);
        Assert.Equal("DROP FUNCTION IF EXISTS [dbo].[f]", plan.Statements[0]);
        Assert.StartsWith("CREATE FUNCTION dbo.f()", plan.Statements[1]);
    }

    [Fact]
    public void RenamedTriggerReplacesTheOldOne()
    {
        var plan = Save("CREATE TRIGGER dbo.tr_b ON dbo.t AFTER INSERT AS SELECT 1", "CREATE TRIGGER dbo.tr_a ON dbo.t AFTER INSERT AS SELECT 1", SchemaObjectKind.Trigger, new DatabaseObjectInfo("tr_a", "TRIGGER", Identity: "t"));
        Assert.Equal("DROP TRIGGER IF EXISTS [dbo].[tr_a]", plan.Statements[0]);
        Assert.True(plan.Atomic);
    }

    [Fact]
    public void SsmsScriptWithGoIsAccepted()
    {
        var plan = Save("SET ANSI_NULLS ON\nGO\nCREATE PROCEDURE dbo.usp_x AS BEGIN SELECT 1; SELECT 2; END\nGO\n");
        Assert.Equal(["SET ANSI_NULLS ON", "ALTER PROCEDURE dbo.usp_x AS BEGIN SELECT 1; SELECT 2; END"], plan.Statements);
        Assert.True(plan.Atomic);
    }

    [Fact]
    public void RunTemplateShowsTypesAndReadsOutputParameters()
    {
        var sql = SchemaObjectSql.RunTemplate(DatabaseKind.SqlServer, "dbo", Procedure, ["@nome NVARCHAR(50)", "@prezzo DECIMAL(10,2)", "@totale INT OUTPUT", "@righe [dbo].[Tipo] READONLY"]);
        Assert.Equal("""
            DECLARE @totale INT = NULL;
            DECLARE @righe [dbo].[Tipo]; -- INSERT INTO @righe …
            EXEC [dbo].[usp_x]
              @nome = NULL /* NVARCHAR(50) */,
              @prezzo = NULL /* DECIMAL(10,2) */,
              @totale = @totale OUTPUT,
              @righe = @righe;
            SELECT @totale AS [totale];
            """.ReplaceLineEndings("\n"), sql);
        Assert.Single(SqlScriptSplitter.Split(sql, DatabaseKind.SqlServer));
        Assert.Equal("EXEC [dbo].[usp_x];", SchemaObjectSql.RunTemplate(DatabaseKind.SqlServer, "dbo", Procedure, []));
    }

    [Fact]
    public void AlterDefinitionsHaveAName() => Assert.Equal("usp_x", SchemaObjectSql.DefinedName("ALTER PROCEDURE [dbo].[usp_x] AS SELECT 1"));
}

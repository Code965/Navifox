using Navifox.Core;
using Navifox.Core.Models;
using Xunit;

namespace Navifox.Tests;

public sealed class SqlScriptFileTests
{
    private static string Propose(string name, params string[] files) => SqlScriptFile.ProposeName(files, DatabaseKind.SqlServer, "dbo", name);

    [Fact]
    public void FollowsTheNamesAlreadyInTheFolder()
    {
        string[] files = ["1 - Create [dbo].[usp_insertUser].sql", "12 - Create [dbo].[usp_findUserById].sql", "9 - Create [dbo].[usp_insertNotes].sql"];
        Assert.Equal("13 - Create [dbo].[usp_insertBacheca].sql", Propose("usp_insertBacheca", files));
        Assert.Equal("9 - Create [dbo].[usp_insertNotes].sql", Propose("usp_InsertNotes", files));
        Assert.Equal("13 - Create [dbo].[usp_findUser].sql", Propose("usp_findUser", files));
        Assert.Equal("dbo.usp_x.sql", Propose("usp_x"));
        Assert.Equal("dbo.a_b.sql", Propose("a/b"));
        Assert.Equal("f.sql", SqlScriptFile.ProposeName([], DatabaseKind.MySql, "db", "f"));
    }

    [Fact]
    public void ContentCanBeExecutedAsAScript()
    {
        const string procedure = "CREATE PROCEDURE [dbo].[p] AS\nBEGIN\n  SELECT 1;\n  SELECT 2;\nEND";
        var sql = SqlScriptFile.Content(DatabaseKind.SqlServer, procedure);
        Assert.Equal("SET ANSI_NULLS ON\r\nGO\r\n\r\nSET QUOTED_IDENTIFIER ON\r\nGO\r\n\r\n" + procedure.Replace("\n", "\r\n") + "\r\nGO\r\n", sql);
        Assert.Equal(3, SqlScriptSplitter.Split(sql, DatabaseKind.SqlServer).Count());
        Assert.Equal(sql, SqlScriptFile.Content(DatabaseKind.SqlServer, sql));
        Assert.Single(SqlScriptSplitter.Split(SqlScriptFile.Content(DatabaseKind.MySql, "CREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END"), DatabaseKind.MySql));
    }
}

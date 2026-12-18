using DeveloperTools.Tools;
using DeveloperTools.Tools.Formatting;
using Xunit;

namespace DeveloperTools.Tests;

public class SqlFormatterTests
{
    static string F(string input, string newLine = "\n")
    {
        var options = new FormatOptions("    ", newLine);
        var r = new SqlFormatter().Format(input, options);
        Assert.True(r.IsOk, r.Error);
        Assert.True(FormatCore.OnlyWhitespaceChanged(input, r.Text!));
        // Idempotent: formatting the output again changes nothing.
        var again = new SqlFormatter().Format(r.Text!, options);
        Assert.Equal(r.Text, again.Text);
        return r.Text!;
    }

    [Fact]
    public void Select_laid_out() =>
        Assert.Equal("select\n    a,\n    b\nfrom t\nwhere x = 1\n    and y = 2\norder by a;",
            F("select a, b from t where x = 1 and y = 2 order by a;"));

    [Fact]
    public void Keyword_case_kept() =>
        Assert.Equal("Select\n    a\nFrom t\nWHERE x = 1", F("Select a From t WHERE x = 1"));

    [Fact]
    public void Joins_and_on() =>
        Assert.Equal(
            "select\n    a.x\nfrom a\ninner join b\non a.id = b.id\n    and a.k = b.k\nleft outer join c\non c.id = a.id",
            F("select a.x from a inner join b on a.id = b.id and a.k = b.k left outer join c on c.id = a.id"));

    [Fact]
    public void Subquery_indented() =>
        Assert.Equal(
            "select\n    a\nfrom (\n    select\n        b\n    from t\n    where c = 1\n) x\nwhere a in (\n    select\n        1\n)",
            F("select a from (select b from t where c = 1) x where a in (select 1)"));

    [Fact]
    public void In_list_and_function_calls_stay_inline() =>
        Assert.Equal("select\n    count(*),\n    coalesce(a, b)\nfrom t\nwhere x in (1, 2, 3)",
            F("select count(*), coalesce(a, b) from t where x in (1, 2, 3)"));

    [Fact]
    public void Case_when_on_own_lines() =>
        Assert.Equal(
            "select\n    case\n        when status = 'active' and region = 'emea' then 'European active customer'\n" +
            "        when status = 'pending' then 'Waiting'\n        else 'Other'\n    end as label\nfrom t",
            F("select case when status = 'active' and region = 'emea' then 'European active customer' " +
              "when status = 'pending' then 'Waiting' else 'Other' end as label from t"));

    [Fact]
    public void Short_case_stays_inline() =>
        Assert.Equal("select\n    case when a = 1 then 'x' else 'y' end\nfrom t",
            F("select case when a = 1 then 'x' else 'y' end from t"));

    [Fact]
    public void Multi_row_values_one_row_per_line()
    {
        Assert.Equal("insert into t (a, b)\nvalues\n    (1, 'x'),\n    (2, 'y');",
            F("insert into t (a, b) values (1, 'x'), (2, 'y');"));
        Assert.Equal("insert into t (a)\nvalues (1)", F("insert into t (a) values (1)"));
    }

    [Fact]
    public void Create_table_one_column_per_line() =>
        Assert.Equal("create table t (\n    id int primary key,\n    price decimal(10,2),\n    name varchar(50) not null\n);",
            F("create table t (id int primary key, price decimal(10,2), name varchar(50) not null);"));

    [Fact]
    public void Update_set_one_assignment_per_line() =>
        Assert.Equal("update t\nset\n    a = 1,\n    b = 2\nwhere id = 3;", F("update t set a = 1, b = 2 where id = 3;"));

    [Fact]
    public void Delete_keeps_from_on_the_delete_line() =>
        Assert.Equal("delete from t\nwhere a = 1;", F("delete from t where a = 1;"));

    [Fact]
    public void With_cte_laid_out() =>
        Assert.Equal("with a as (\n    select\n        1 x\n), b as (\n    select\n        2 y\n)\nselect\n    *\nfrom a, b;",
            F("with a as (select 1 x), b as (select 2 y) select * from a, b;"));

    [Fact]
    public void Other_statements_keep_breaks_fix_indent() =>
        Assert.Equal(
            "DECLARE @a int,\n@b int;\n\nIF @a = 1\nBEGIN\n    SET @a = 2;\n    SET @b = 3\nEND",
            F("DECLARE @a int,\n@b int;\nIF @a = 1\nBEGIN\nSET @a = 2;\n  SET @b = 3\nEND"));

    [Fact]
    public void Braceless_if_body_is_indented_and_continuations_keep_their_offset() =>
        Assert.Equal("IF @a = 1\n    SELECT 1\nELSE\n    EXEC p @x = 1,\n           @y = 2",
            F("IF @a = 1\nSELECT 1\nELSE\nEXEC p @x = 1,\n       @y = 2"));

    [Fact]
    public void Go_lines_kept() =>
        Assert.Equal("select\n    1\nGO\n\nselect\n    2\ngo 5\n", F("select 1\nGO\nselect 2\ngo 5\n"));

    [Fact]
    public void Statements_separated_by_one_blank_line() =>
        Assert.Equal("select\n    1;\n\nselect\n    2;", F("select 1;select 2;"));

    [Fact]
    public void Dollar_quoted_body_copied()
    {
        const string input = "create function f() returns int as $$\nbegin\n  return  1;   \nend\n$$ language plpgsql;";
        Assert.Equal(input, F(input));
    }

    [Fact]
    public void Strings_quoted_identifiers_and_comments_untouched() =>
        Assert.Equal("select\n    'a  b',\n    [my col],\n    `x`,\n    \"y\" -- c\nfrom t",
            F("select 'a  b', [my col], `x`, \"y\" -- c\nfrom t"));

    [Fact]
    public void Multi_line_string_keeps_its_trailing_spaces()
    {
        var r = new SqlFormatter().Format("select 'a  \n  b' from t", new FormatOptions("    ", "\n"));
        Assert.True(r.IsOk);
        Assert.Equal("select\n    'a  \n  b'\nfrom t", r.Text);
    }

    [Fact]
    public void Unterminated_string_fails()
    {
        var r = new SqlFormatter().Format("select 1;\nselect 'abc", new FormatOptions("    ", "\n"));
        Assert.False(r.IsOk);
        Assert.Equal((2, 8), (r.Line, r.Column));
        Assert.False(new SqlFormatter().Format("select /* x", new FormatOptions("    ", "\n")).IsOk);
        Assert.False(new SqlFormatter().Format("select [x", new FormatOptions("    ", "\n")).IsOk);
        Assert.False(new SqlFormatter().Format("select $$ x", new FormatOptions("    ", "\n")).IsOk);
    }

    [Fact]
    public void Unbalanced_parentheses_and_stray_end_fail()
    {
        var open = new SqlFormatter().Format("select (1,\n2", new FormatOptions("    ", "\n"));
        Assert.False(open.IsOk);
        Assert.Equal((1, 8), (open.Line, open.Column));
        var close = new SqlFormatter().Format("select 1)\n", new FormatOptions("    ", "\n"));
        Assert.False(close.IsOk);
        Assert.Equal((1, 9), (close.Line, close.Column));
        var end = new SqlFormatter().Format("select 1;\nEND", new FormatOptions("    ", "\n"));
        Assert.False(end.IsOk);
        Assert.Equal((2, 1), (end.Line, end.Column));
        Assert.False(new SqlFormatter().Format("IF 1 = 1 BEGIN\nselect 1;", new FormatOptions("    ", "\n")).IsOk);
    }

    [Fact]
    public void Crlf_stays_crlf() =>
        Assert.Equal("select\r\n    a\r\nfrom t\r\n", F("select a\r\nfrom t\r\n", "\r\n"));

    [Fact]
    public void Missing_final_newline_stays_missing() =>
        Assert.Equal("select\n    1", F("select 1"));

    [Fact]
    public void Formatted_script_is_unchanged()
    {
        const string script =
            "-- schema\ncreate table t (\n    id int,\n    name varchar(20)\n);\n\ninsert into t (id)\nvalues (1);\n\n" +
            "select\n    id\nfrom t\nwhere id = 1\n    and id < 5\norder by id;\n";
        Assert.Equal(script, F(script));
    }

    [Fact]
    public void Tsql_procedure_body_laid_out_at_block_indent() =>
        Assert.Equal("CREATE PROCEDURE p @id int AS BEGIN\n    SELECT\n        a\n    FROM t\n    WHERE id = @id;\nEND",
            F("CREATE PROCEDURE p @id int AS BEGIN SELECT a FROM t WHERE id = @id; END"));

    [Fact]
    public void Begin_tran_is_not_a_block() =>
        Assert.Equal("BEGIN TRAN\nupdate t set a = 1;\n\nCOMMIT", F("BEGIN TRAN\nupdate t set a = 1;\nCOMMIT"));

    [Fact]
    public void Between_and_is_not_broken() =>
        Assert.Equal("select\n    a\nfrom t\nwhere x between 1 and 2\n    and y = 3",
            F("select a from t where x between 1 and 2 and y = 3"));

    [Fact]
    public void And_inside_parentheses_does_not_break() =>
        Assert.Equal("select\n    a\nfrom t\nwhere (a = 1 or b = 2)\n    and c = 3",
            F("select a from t where (a = 1 or b = 2) and c = 3"));

    [Fact]
    public void Line_comment_in_a_select_list_ends_its_line() =>
        Assert.Equal("select\n    a, -- first\n    b\nfrom t", F("select a, -- first\n b from t"));

    [Fact]
    public void Standalone_comment_stays_above_the_next_clause() =>
        Assert.Equal("select\n    a\n-- the table\nfrom t", F("select a\n-- the table\nfrom t"));

    [Fact]
    public void Block_comment_stays_attached_to_the_token_after_it() =>
        Assert.Equal("select\n    a\n/* t */ from t", F("select a /* t */ from t"));

    [Fact]
    public void Temp_tables_and_variables_are_identifiers() =>
        Assert.Equal("select\n    @x = a\nfrom #tmp\nwhere b = @y", F("select @x = a from #tmp where b = @y"));

    [Fact]
    public void Leading_comma_style_gets_no_space_before_the_comma() =>
        Assert.Equal("select\n    a,\n    b\nfrom t", F("select a\n  , b\nfrom t"));

    [Fact]
    public void Registered_for_sql() =>
        Assert.IsType<SqlFormatter>(Formatters.BuiltInFor("sql", FileKind.Text));

    [Fact]
    public void Select_modifiers_union_and_scalar_subquery()
    {
        Assert.Equal("select distinct top 5\n    a,\n    (\n        select\n            max(x)\n        from u\n    ) m\nfrom t\nunion all\nselect\n    b,\n    1\nfrom v for update;",
            F("select distinct top 5 a, (select max(x) from u) m from t union all select b, 1 from v for update;"));
        Assert.Equal("select top (10) percent with ties\n    a\nfrom t", F("select top (10) percent with ties a from t"));
    }

    [Fact]
    public void Left_function_is_not_a_join() =>
        Assert.Equal("select\n    left(a, 2),\n    right (b, 1)\nfrom t", F("select left(a, 2), right (b, 1) from t"));

    [Fact]
    public void Nested_long_case_indents_one_level_per_case() =>
        Assert.Equal(
            "select\n    case\n        when a = 1 then case when b = 1 then 'one-one' else 'one-other' end\n" +
            "        when a = 2 then 'a really rather long literal to push the whole expression past the limit'\n" +
            "        else null\n    end\nfrom t",
            F("select case when a = 1 then case when b = 1 then 'one-one' else 'one-other' end " +
              "when a = 2 then 'a really rather long literal to push the whole expression past the limit' else null end from t"));

    [Fact]
    public void Comments_in_front_of_a_statement_stay_attached()
    {
        Assert.Equal("-- first\n-- second\nselect\n    1;\n\n/* header */\nselect\n    2;",
            F("-- first\n-- second\n\nselect 1;\n/* header */\n\nselect 2;"));
        Assert.Equal("select\n    1; -- done\n\nselect\n    2;", F("select 1; -- done\nselect 2;"));
    }

    [Fact]
    public void Merge_statement() =>
        Assert.Equal("merge into t as x\nusing s\non x.id = s.id\nwhen matched then\nupdate\nset\n    x.a = s.a\nwhen not matched then\ninsert (id)\nvalues (s.id);",
            F("merge into t as x using s on x.id = s.id when matched then update set x.a = s.a when not matched then insert (id) values (s.id);"));

    [Fact]
    public void Try_catch_blocks_and_blank_lines_inside_blocks() =>
        Assert.Equal("BEGIN TRY\n    update t\n    set\n        a = 1;\n\n    select\n        a\n    from t;\nEND TRY\nBEGIN CATCH\n    THROW;\nEND CATCH",
            F("BEGIN TRY\nupdate t set a = 1;\n\n\nselect a from t;\nEND TRY\nBEGIN CATCH\nTHROW;\nEND CATCH"));

    [Fact]
    public void Case_end_is_not_a_block_end() =>
        Assert.Equal("IF 1 = 1 BEGIN\n    SET @a = CASE WHEN 1 = 1 THEN 1 ELSE 2 END;\nEND",
            F("IF 1 = 1 BEGIN\nSET @a = CASE WHEN 1 = 1 THEN 1 ELSE 2 END;\nEND"));

    [Fact]
    public void Other_statement_lines_inside_parentheses_are_indented() =>
        Assert.Equal("ALTER TABLE t ADD (\n    a int,\n    b int\n);", F("ALTER TABLE t ADD (\na int,\n    b int\n);"));

    [Fact]
    public void Postgres_escape_strings_and_tag_dollar_bodies() =>
        Assert.Equal("select\n    E'it\\'s',\n    $q$ a  'b' $q$,\n    $1\nfrom t", F("select E'it\\'s', $q$ a  'b' $q$, $1 from t"));

    [Fact]
    public void Indent_unit_follows_the_option()
    {
        var r = new SqlFormatter().Format("select a from t where b = 1 and c = 2", new FormatOptions("\t", "\n"));
        Assert.Equal("select\n\ta\nfrom t\nwhere b = 1\n\tand c = 2", r.Text);
    }

    [Fact]
    public void Mysql_end_if_does_not_close_the_procedure_block() =>
        Assert.Equal("CREATE PROCEDURE p() BEGIN\n    IF x THEN SET y = 1;\n    END IF;\nEND",
            F("CREATE PROCEDURE p() BEGIN IF x THEN SET y = 1; END IF; END"));

    [Fact]
    public void Plsql_loop_and_case_statements_format()
    {
        Assert.Equal("BEGIN\n    LOOP\n    x := x + 1;\n    END LOOP;\nEND;",
            F("BEGIN\nLOOP\nx := x + 1;\nEND LOOP;\nEND;"));
        Assert.Equal("BEGIN\n    CASE x WHEN 1 THEN y := 1;\n    END CASE;\n    WHILE a LOOP b := 1;\n    END WHILE;\nEND",
            F("BEGIN CASE x WHEN 1 THEN y := 1; END CASE; WHILE a LOOP b := 1; END WHILE; END"));
    }

    [Fact]
    public void Go_lines_may_carry_a_count_and_comments()
    {
        Assert.Equal("select\n    1\nGO -- batch\n\nselect\n    2", F("select 1\nGO -- batch\nselect 2"));
        Assert.Equal("select\n    1\nGO /* x */\n\nselect\n    2", F("select 1\nGO /* x */\nselect 2"));
        Assert.Equal("select\n    1\nGO 5 -- repeat\n\nselect\n    2", F("select 1\nGO 5 -- repeat\nselect 2"));
    }

    [Fact]
    public void Go_with_a_multi_line_block_comment_stays_a_go_line()
    {
        var r = new SqlFormatter().Format("select 1\nGO /* a  \n b */\nselect 2", new FormatOptions("    ", "\n"));
        Assert.True(r.IsOk);
        Assert.Equal("select\n    1\nGO /* a  \n b */\n\nselect\n    2", r.Text);
    }

    [Fact]
    public void Go_followed_by_code_on_the_same_line_is_not_a_go_line() =>
        Assert.Equal("select\n    1 go\nfrom t", F("select 1 go from t"));
}

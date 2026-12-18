using System.Collections.Generic;

namespace DeveloperTools.Tools.Formatting;

/// <summary>
/// Re-flows one query statement: major clauses start lines at the statement's indent, select-list items and SET
/// assignments go one per line, AND / OR break in WHERE / ON / HAVING, subqueries and long CASE expressions are indented.
/// Between two tokens that stay on one line the original spacing is kept (one space if there was any whitespace).
/// </summary>
internal sealed class SqlQueryWriter
{
    private enum Clause { None, Select, Set, Where, Having, On, Values, Other }
    private enum ScopeKind { Query, Paren, CreateTable, Case }

    private sealed class Scope
    {
        public ScopeKind Kind;
        public int Level;
        public int CloseLevel;
        public bool IsRoot;
        public Clause Clause;
        public int FirstIdx;
        public int ItemStart = -1;
        public bool NewItem;
        public int Between;
        public bool ValuesMulti;
        public bool Merge;
        public bool Inline;
    }

    private static readonly HashSet<string> JoinWords = ["INNER", "LEFT", "RIGHT", "FULL", "CROSS", "OUTER", "NATURAL", "JOIN"];
    private static readonly HashSet<string> JoinModifiers = ["INNER", "LEFT", "RIGHT", "FULL", "CROSS", "OUTER", "NATURAL"];

    private readonly List<SqlToken> _t;
    private readonly SqlOut _o;
    private readonly bool _createTable;
    private readonly int[] _match;
    private readonly int[] _caseEnd;
    private readonly Stack<Scope> _scopes = new();
    private readonly List<(SqlToken Tok, bool OwnLine)> _pending = [];
    private bool _createDone;
    private bool _mustBreak;
    private int _breakLevel;

    private SqlQueryWriter(SqlItem item, SqlOut o, bool createTable)
    {
        _t = item.Tokens;
        _o = o;
        _createTable = createTable;
        _match = new int[_t.Count];
        _caseEnd = new int[_t.Count];
        System.Array.Fill(_match, -1);
        System.Array.Fill(_caseEnd, -1);
        var parens = new Stack<int>();
        var cases = new Stack<int>();
        for (var i = 0; i < _t.Count; i++)
        {
            if (_t[i].IsPunct('(')) parens.Push(i);
            else if (_t[i].IsPunct(')') && parens.Count > 0) _match[parens.Pop()] = i;
            else if (_t[i].IsWord("CASE")) cases.Push(i);
            else if (_t[i].IsWord("END") && cases.Count > 0) _caseEnd[cases.Pop()] = i;
        }
        _baseLevel = item.Depth;
    }

    private readonly int _baseLevel;

    public static void Write(SqlItem item, SqlOut o, bool createTable) => new SqlQueryWriter(item, o, createTable).Run();

    private void Run()
    {
        _o.LineLevel = _baseLevel;
        _o.Indent(_baseLevel);
        _scopes.Push(new Scope { Kind = ScopeKind.Query, Level = _baseLevel, IsRoot = true, FirstIdx = NextReal(0) });
        for (var i = 0; i < _t.Count; i++)
        {
            var tok = _t[i];
            if (tok.IsComment)
            {
                if (tok.Kind == SqlKind.LineComment && tok.NewlinesBefore == 0 && i > 0)
                {
                    Emit(tok, null);
                    continue;
                }
                var ownLine = (tok.NewlinesBefore > 0 || i == 0)
                              && (tok.Kind == SqlKind.LineComment || i + 1 >= _t.Count || _t[i + 1].NewlinesBefore > 0);
                _pending.Add((tok, ownLine));
                continue;
            }

            Emit(tok, Layout(i, tok));
            After(i, tok);
        }

        foreach (var (tok, ownLine) in _pending)
            Put(tok, ownLine ? _o.LineLevel : null);
        _pending.Clear();
    }

    // --- output -------------------------------------------------------------------------------------------------

    /// <summary>Writes the comments waiting in front of <paramref name="real"/>, then the token. A newline at <paramref name="req"/> goes before the first of them.</summary>
    private void Emit(SqlToken real, int? req)
    {
        var level = req ?? _o.LineLevel;
        var first = true;
        foreach (var (tok, ownLine) in _pending)
        {
            if (ownLine)
            {
                Put(tok, level);
                _mustBreak = true;
                _breakLevel = level;
            }
            else
                Put(tok, first ? req : null);
            first = false;
        }
        _pending.Clear();
        Put(real, first ? req : null);
    }

    private void Put(SqlToken tok, int? force)
    {
        if (!_o.LineEmpty)
        {
            if (force is { } level)
                _o.StartLine(level);
            else if (_mustBreak)
                _o.StartLine(_breakLevel);
            else if (tok.SpaceBefore && !(tok.IsPunct(',') && tok.NewlinesBefore > 0))
                _o.Append(" ");
        }
        _mustBreak = false;
        _o.Append(tok.Text);
        if (tok.Kind == SqlKind.LineComment)
        {
            _mustBreak = true;
            _breakLevel = _o.LineLevel;
        }
    }

    // --- layout decisions ---------------------------------------------------------------------------------------

    /// <summary>The indent level of a newline to start before the token, or null to continue the line.</summary>
    private int? Layout(int i, SqlToken tok)
    {
        var sc = _scopes.Peek();
        if (tok.IsPunct(')'))
            return sc.Kind switch
            {
                ScopeKind.Query when !sc.IsRoot => sc.CloseLevel,
                ScopeKind.CreateTable => sc.Level,
                _ => null
            };

        var u = tok.Kind == SqlKind.Word ? tok.Upper : null;
        switch (sc.Kind)
        {
            case ScopeKind.Case:
                if (sc.Inline) return null;
                return u switch { "WHEN" or "ELSE" => sc.Level + 1, "END" => sc.Level, _ => null };
            case ScopeKind.Paren:
                return null;
            case ScopeKind.CreateTable:
                if (!sc.NewItem) return null;
                sc.NewItem = false;
                return sc.Level + 1;
        }

        if (u is not null && Major(i, u, sc))
            return sc.Level;
        if (u == "BETWEEN")
            sc.Between++;
        else if (u == "AND" && sc.Between > 0)
            sc.Between--;
        else if (u is "AND" or "OR" && sc.Clause is Clause.Where or Clause.Having or Clause.On)
            return sc.Level + 1;
        if (sc.NewItem || i == sc.ItemStart)
        {
            sc.NewItem = false;
            sc.ItemStart = -1;
            return sc.Level + 1;
        }
        if (tok.IsPunct('(') && sc.Clause == Clause.Values && sc.ValuesMulti)
            return sc.Level + 1;
        return null;
    }

    private static void Start(Scope sc, Clause clause)
    {
        sc.Clause = clause;
        sc.NewItem = false;
        sc.ItemStart = -1;
        sc.Between = 0;
        sc.ValuesMulti = false;
    }

    /// <summary>True when the word starts a major clause (a new line at the scope's level); updates the scope's clause.</summary>
    private bool Major(int i, string u, Scope sc)
    {
        var prev = PrevReal(i);
        switch (u)
        {
            case "SELECT":
                Start(sc, Clause.Select);
                sc.ItemStart = ItemStartAfterSelect(i);
                return true;
            case "FROM":
                if (prev is not null && (prev.IsWord("DELETE") || prev.IsWord("DISTINCT")))
                    return false;
                Start(sc, Clause.Other);
                return true;
            case "WHERE":
                Start(sc, Clause.Where);
                return true;
            case "HAVING":
                Start(sc, Clause.Having);
                return true;
            case "GROUP" or "ORDER":
                var by = NextReal(i + 1);
                if (by >= _t.Count || !_t[by].IsWord("BY"))
                    return false;
                Start(sc, Clause.Other);
                return true;
            case "LIMIT" or "OFFSET" or "UNION" or "EXCEPT" or "INTERSECT" or "INSERT" or "DELETE" or "RETURNING":
                Start(sc, Clause.Other);
                return true;
            case "UPDATE":
                if (prev is not null && prev.IsWord("FOR"))
                    return false;
                Start(sc, Clause.Other);
                return true;
            case "VALUES":
                Start(sc, Clause.Values);
                sc.ValuesMulti = CountRows(i) > 1;
                return true;
            case "SET":
                Start(sc, Clause.Set);
                sc.ItemStart = NextReal(i + 1);
                return true;
            case "WITH":
                if (i != sc.FirstIdx) return false;
                Start(sc, Clause.Other);
                return true;
            case "MERGE":
                sc.Merge = true;
                Start(sc, Clause.Other);
                return true;
            case "USING" or "WHEN":
                if (!sc.Merge) return false;
                Start(sc, Clause.Other);
                return true;
            case "ON":
                Start(sc, Clause.On);
                return true;
        }

        if (!JoinWords.Contains(u))
            return false;
        var next = NextReal(i + 1);
        if (u is "LEFT" or "RIGHT" && next < _t.Count && _t[next].IsPunct('('))
            return false;
        if (prev is not null && prev.Kind == SqlKind.Word && JoinModifiers.Contains(prev.Upper))
            return false;
        Start(sc, Clause.Other);
        return true;
    }

    private void After(int i, SqlToken tok)
    {
        var sc = _scopes.Peek();
        if (tok.Kind == SqlKind.Punct)
        {
            switch (tok.Text[0])
            {
                case ',':
                    if ((sc.Kind == ScopeKind.Query && sc.Clause is Clause.Select or Clause.Set) || sc.Kind == ScopeKind.CreateTable)
                        sc.NewItem = true;
                    break;
                case '(':
                    var next = NextReal(i + 1);
                    if (next < _t.Count && _t[next].Kind == SqlKind.Word && _t[next].Upper is "SELECT" or "WITH")
                        _scopes.Push(new Scope
                        {
                            Kind = ScopeKind.Query, Level = _o.LineLevel + 1, CloseLevel = _o.LineLevel, FirstIdx = next
                        });
                    else if (_createTable && !_createDone && sc.Kind == ScopeKind.Query && sc.IsRoot)
                    {
                        _createDone = true;
                        _scopes.Push(new Scope { Kind = ScopeKind.CreateTable, Level = sc.Level, NewItem = true });
                    }
                    else
                        _scopes.Push(new Scope { Kind = ScopeKind.Paren });
                    break;
                case ')':
                    if (!sc.IsRoot && sc.Kind != ScopeKind.Case)
                        _scopes.Pop();
                    break;
            }
        }
        else if (tok.Kind == SqlKind.Word)
        {
            if (tok.Upper == "CASE" && _caseEnd[i] >= 0)
                _scopes.Push(new Scope { Kind = ScopeKind.Case, Level = _o.LineLevel, Inline = IsShortCase(i) });
            else if (tok.Upper == "END" && sc.Kind == ScopeKind.Case)
                _scopes.Pop();
        }
    }

    // --- lookahead helpers --------------------------------------------------------------------------------------

    private int NextReal(int j)
    {
        while (j < _t.Count && _t[j].IsComment) j++;
        return j;
    }

    private SqlToken? PrevReal(int i)
    {
        for (var k = i - 1; k >= 0; k--)
            if (!_t[k].IsComment)
                return _t[k];
        return null;
    }

    /// <summary>Index of the first select-list item, after DISTINCT / ALL / TOP n [PERCENT] [WITH TIES] / DISTINCT ON (…).</summary>
    private int ItemStartAfterSelect(int select)
    {
        var j = NextReal(select + 1);
        while (j < _t.Count)
        {
            var w = _t[j];
            if (w.IsWord("DISTINCT"))
            {
                j = NextReal(j + 1);
                var open = NextReal(j + 1);
                if (j < _t.Count && _t[j].IsWord("ON") && open < _t.Count && _t[open].IsPunct('(') && _match[open] >= 0)
                    j = NextReal(_match[open] + 1);
            }
            else if (w.IsWord("ALL"))
                j = NextReal(j + 1);
            else if (w.IsWord("TOP"))
            {
                j = NextReal(j + 1);
                if (j < _t.Count && _t[j].IsPunct('(') && _match[j] >= 0)
                    j = NextReal(_match[j] + 1);
                else
                    j = NextReal(j + 1);
                if (j < _t.Count && _t[j].IsWord("PERCENT"))
                    j = NextReal(j + 1);
                if (j < _t.Count && _t[j].IsWord("WITH") && NextReal(j + 1) < _t.Count && _t[NextReal(j + 1)].IsWord("TIES"))
                    j = NextReal(NextReal(j + 1) + 1);
            }
            else
                break;
        }
        return j;
    }

    /// <summary>Number of top-level <c>( … )</c> rows after VALUES.</summary>
    private int CountRows(int values)
    {
        var j = NextReal(values + 1);
        var rows = 0;
        while (j < _t.Count && _t[j].IsPunct('(') && _match[j] >= 0)
        {
            rows++;
            j = NextReal(_match[j] + 1);
            if (j < _t.Count && _t[j].IsPunct(','))
                j = NextReal(j + 1);
            else
                break;
        }
        return rows;
    }

    /// <summary>A CASE whose single-line text (CASE … END) fits in 80 characters.</summary>
    private bool IsShortCase(int i)
    {
        var length = 0;
        for (var k = i; k <= _caseEnd[i]; k++)
        {
            var tk = _t[k];
            if (tk.Kind == SqlKind.LineComment || tk.Text.Contains('\n'))
                return false;
            length += tk.Text.Length + (k > i && tk.SpaceBefore ? 1 : 0);
        }
        return length <= 80;
    }
}

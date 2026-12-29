using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace SqlSugar
{
    /// <summary>
    /// Gives the parameters of a clause the names the joined tables have in the join expression, by position.
    /// Throws, as before, where a rename could change the meaning of the query:
    /// the name belongs to another joined table (swapped names of a self join), a sub query already uses the alias,
    /// or the clause comes after Select and its parameter is no longer a joined table.
    /// A parameter the clause does not use is always safe.
    /// </summary>
    internal class JoinAliasReplacer : ExpressionVisitor
    {
        private readonly Dictionary<ParameterExpression, ParameterExpression> _aliases;

        private JoinAliasReplacer(Dictionary<ParameterExpression, ParameterExpression> aliases)
        {
            _aliases = aliases;
        }

        internal static LambdaExpression Replace(LambdaExpression clause, IList<ParameterExpression> tables, string methodName, bool isAfterSelect)
        {
            var count = Math.Min(clause.Parameters.Count, tables.Count);
            var isNewTable = clause.Parameters.Count > tables.Count;
            var isSame = !isNewTable || !tables.Any(it => IsSameName(it.Name, clause.Parameters[count].Name));
            for (int i = 0; i < count && isSame; i++)
            {
                isSame = IsSameName(clause.Parameters[i].Name, tables[i].Name);
            }
            if (isSame)
            {
                return clause;
            }
            var used = new UsedNames(clause);
            var aliases = new Dictionary<ParameterExpression, ParameterExpression>();
            for (int i = 0; i < count; i++)
            {
                var parameter = clause.Parameters[i];
                var table = tables[i];
                if (IsSameName(parameter.Name, table.Name))
                {
                    continue;
                }
                var isAmbiguous = used.Parameters.Contains(parameter) &&
                                  (isAfterSelect ||
                                   used.HasExternalLambda ||
                                   parameter.Type != table.Type ||
                                   tables.Any(it => IsSameName(it.Name, parameter.Name)) ||
                                   used.InnerNames.Any(it => IsSameName(it, table.Name)));
                Check.Exception(isAmbiguous, ErrorMessage.ExpressionCheck, table.Name, methodName, parameter.Name);
                aliases.Add(parameter, Expression.Parameter(parameter.Type, table.Name));
            }
            if (isNewTable)
            {
                var newTable = clause.Parameters[count];
                var sameName = tables.FirstOrDefault(it => IsSameName(it.Name, newTable.Name));
                Check.Exception(sameName != null, ErrorMessage.ExpressionCheck, sameName?.Name, methodName, newTable.Name);
            }
            return (LambdaExpression)new JoinAliasReplacer(aliases).Visit(clause);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            return _aliases.TryGetValue(node, out var alias) ? alias : node;
        }

        private static bool IsSameName(string left, string right)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        private class UsedNames : ExpressionVisitor
        {
            private readonly LambdaExpression _clause;
            internal HashSet<ParameterExpression> Parameters { get; } = new HashSet<ParameterExpression>();
            internal HashSet<string> InnerNames { get; } = new HashSet<string>();
            /// <summary>The clause uses a lambda kept in a variable: its parameter names are not visible here.</summary>
            internal bool HasExternalLambda { get; private set; }

            internal UsedNames(LambdaExpression clause)
            {
                _clause = clause;
                Visit(clause.Body);
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                if (_clause.Parameters.Contains(node))
                    Parameters.Add(node);
                else if (node.Name != null)
                    InnerNames.Add(node.Name);
                return node;
            }

            protected override Expression VisitMember(MemberExpression node)
            {
                if (typeof(Expression).IsAssignableFrom(node.Type))
                    HasExternalLambda = true;
                return base.VisitMember(node);
            }
        }
    }
}

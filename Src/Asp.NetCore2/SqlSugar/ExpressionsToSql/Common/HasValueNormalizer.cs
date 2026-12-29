using System.Linq.Expressions;
using System.Reflection;

namespace SqlSugar
{
    /// <summary>
    /// Turns Nullable.HasValue into a comparison with null before a condition is translated.
    /// The resolvers lose the NOT or the AND/OR of !x.HasValue in some positions: !value.HasValue alone
    /// became "3 IS NOT NULL", which matches every row, and a &amp;&amp; (!b.HasValue || c) lost its OR.
    /// column.HasValue is translated correctly and is left alone.
    /// </summary>
    internal class HasValueNormalizer : ExpressionVisitor
    {
        private static readonly HasValueNormalizer Instance = new HasValueNormalizer();

        internal static Expression Normalize(Expression condition)
        {
            return Instance.Visit(condition);
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            if (node.NodeType == ExpressionType.Not && GetNullable(node.Operand) is Expression value)
            {
                return CompareWithNull(value, hasValue: false);
            }
            return base.VisitUnary(node);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if ((node.NodeType == ExpressionType.Equal || node.NodeType == ExpressionType.NotEqual) && node.Type == typeof(bool))
            {
                var value = GetNullable(node.Left) ?? GetNullable(node.Right);
                var constant = (node.Left as ConstantExpression ?? node.Right as ConstantExpression)?.Value;
                if (value != null && constant is bool expected)
                {
                    return CompareWithNull(value, expected == (node.NodeType == ExpressionType.Equal));
                }
            }
            return base.VisitBinary(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (GetNullable(node) is Expression value && !HasParameter.In(value))
            {
                return CompareWithNull(value, hasValue: true);
            }
            return base.VisitMember(node);
        }

        private Expression CompareWithNull(Expression value, bool hasValue)
        {
            var type = hasValue ? ExpressionType.NotEqual : ExpressionType.Equal;
            return Expression.MakeBinary(type, Visit(value), Expression.Constant(null, value.Type));
        }

        /// <summary>x of x.HasValue, or null when the expression is something else.</summary>
        private static Expression GetNullable(Expression expression)
        {
            return expression is MemberExpression member && member.Member.Name == "HasValue" && member.Expression != null
                && System.Nullable.GetUnderlyingType(member.Expression.Type) != null
                ? member.Expression
                : null;
        }

        private class HasParameter : ExpressionVisitor
        {
            private bool _found;

            internal static bool In(Expression expression)
            {
                var visitor = new HasParameter();
                visitor.Visit(expression);
                return visitor._found;
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                _found = true;
                return node;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Npgsql;
using NpgsqlTypes;
using System.Text.RegularExpressions;
namespace SqlSugar
{
    public partial class PostgreSQLProvider : AdoProvider
    {
        public PostgreSQLProvider()
        {
            this.IsOpenAsync = true;

            if (StaticConfig.AppContext_ConvertInfinityDateTime == false)
            {
                AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
                AppContext.SetSwitch("Npgsql.DisableDateTimeInfinityConversions", true);
            }
         
        }
        public override IDbConnection Connection
        {
            get
            {
                if (base._DbConnection == null)
                {
                    try
                    {
                        var npgsqlConnectionString = base.Context.CurrentConnectionConfig.ConnectionString;
                        base._DbConnection = new NpgsqlConnection(npgsqlConnectionString);
                    }
                    catch (Exception ex)
                    {
                        Check.Exception(true, ErrorMessage.ConnnectionOpen, ex.Message);
                    }
                }
                return base._DbConnection;
            }
            set
            {
                base._DbConnection = value;
            }
        }

        public override void BeginTran(string transactionName)
        {
            base.BeginTran();
        }
        /// <summary>
        /// Only SqlServer
        /// </summary>
        /// <param name="iso"></param>
        /// <param name="transactionName"></param>
        public override void BeginTran(IsolationLevel iso, string transactionName)
        {
            base.BeginTran(iso);
        }
        public override IDataAdapter GetAdapter()
        {
            return new NpgsqlDataAdapter();
        }
        public override DbCommand GetCommand(string sql, SugarParameter[] parameters)
        {
            NpgsqlCommand sqlCommand = new NpgsqlCommand(sql, (NpgsqlConnection)this.Connection);
            sqlCommand.CommandType = this.CommandType;
            sqlCommand.CommandTimeout = this.CommandTimeOut;
            if (this.Transaction != null)
            {
                sqlCommand.Transaction = (NpgsqlTransaction)this.Transaction;
            }
            if (parameters.HasValue())
            {
                IDataParameter[] ipars = ToIDbDataParameter(parameters);
                sqlCommand.Parameters.AddRange((NpgsqlParameter[])ipars);
            }
            CheckConnection();
            return sqlCommand;
        }
        public override async Task<DbCommand> GetCommandAsync(string sql, SugarParameter[] parameters)
        {
            NpgsqlCommand sqlCommand = new NpgsqlCommand(sql, (NpgsqlConnection)this.Connection);
            sqlCommand.CommandType = this.CommandType;
            sqlCommand.CommandTimeout = this.CommandTimeOut;
            if (this.Transaction != null)
            {
                sqlCommand.Transaction = (NpgsqlTransaction)this.Transaction;
            }
            if (parameters.HasValue())
            {
                IDataParameter[] ipars = ToIDbDataParameter(parameters);
                sqlCommand.Parameters.AddRange((NpgsqlParameter[])ipars);
            }
            await CheckConnectionAsync();
            return sqlCommand;
        }
        /// <summary>
        /// The base version runs the synchronous GetDataSetAll in Task.Run, so it holds a thread-pool thread for the whole
        /// open + query + read. This one awaits each step; tables and columns are built as NpgsqlDataAdapter.Fill(DataSet) does.
        /// </summary>
        public override async Task<DataSet> GetDataSetAllAsync(string sql, params SugarParameter[] parameters)
        {
            if (this.Context.CurrentConnectionConfig?.SqlMiddle?.IsSqlMiddle == true)
                return await base.GetDataSetAllAsync(sql, parameters);
            try
            {
                Async();
                InitParameters(ref sql, parameters);
                if (IsFormat(parameters))
                    sql = FormatSql(sql);
                SetConnectionStart(sql);
                if (this.ProcessingEventStartingSQL != null)
                    ExecuteProcessingSQL(ref sql, ref parameters);
                ExecuteBefore(sql, parameters);
                var token = this.CancellationToken ?? System.Threading.CancellationToken.None;
                var ds = new DataSet();
                using (var sqlCommand = await GetCommandAsync(sql, parameters))
                {
                    using (var reader = await sqlCommand.ExecuteReaderAsync(token))
                    {
                        do
                        {
                            ds.Tables.Add(await ReadTableAsync(reader, token));
                        } while (await reader.NextResultAsync(token));
                    }
                    if (this.IsClearParameters)
                        sqlCommand.Parameters.Clear();
                    ExecuteAfter(sql, parameters);
                }
                return ds;
            }
            catch (Exception ex)
            {
                SugarCatch(ex, sql, parameters);
                CommandType = CommandType.Text;
                if (ErrorEvent != null)
                    ExecuteErrorEvent(sql, parameters, ex);
                throw;
            }
            finally
            {
                if (this.IsAutoClose()) this.Close();
                SetConnectionEnd(sql);
            }
        }
        private static async Task<DataTable> ReadTableAsync(DbDataReader reader, System.Threading.CancellationToken token)
        {
            var table = new DataTable();
            for (int i = 0; i < reader.FieldCount; i++)
            {
                var name = reader.GetName(i).Trim();
                table.Columns.Add(new DataColumn(table.Columns.Contains(name) ? name + i : name, reader.GetFieldType(i)));
            }
            while (await reader.ReadAsync(token))
            {
                var row = table.NewRow();
                for (int i = 0; i < table.Columns.Count; i++)
                {
                    row[i] = reader.GetValue(i);
                }
                table.Rows.Add(row);
            }
            table.AcceptChanges();
            return table;
        }
        public override void SetCommandToAdapter(IDataAdapter dataAdapter, DbCommand command)
        {
            ((NpgsqlDataAdapter)dataAdapter).SelectCommand = (NpgsqlCommand)command;
        }
        /// <summary>
        /// if mysql return MySqlParameter[] pars
        /// if sqlerver return SqlParameter[] pars ...
        /// </summary>
        /// <param name="parameters"></param>
        /// <returns></returns>
        public override IDataParameter[] ToIDbDataParameter(params SugarParameter[] parameters)
        {
            if (parameters == null || parameters.Length == 0) return null;
            NpgsqlParameter[] result = new NpgsqlParameter[parameters.Length];
            int index = 0;
            var isVarchar = this.Context.IsVarchar();
            foreach (var parameter in parameters)
            {
                if (parameter.DbType==System.Data.DbType.Int64&&parameter.Value?.Equals("Result%")==true) 
                {
                    parameter.DbType = System.Data.DbType.AnsiString;
                }
                UNumber(parameter);
                if (parameter.Value == null) parameter.Value = DBNull.Value;
                if (parameter.Value is System.Data.SqlTypes.SqlDateTime && parameter.DbType == System.Data.DbType.AnsiString)
                {
                    parameter.DbType = System.Data.DbType.DateTime;
                    parameter.Value = DBNull.Value;
                }
                if (parameter.IsArray == false && IsArrayValue(parameter.Value))
                {
                    // ANY(@ids): Npgsql takes the array type from the elements (long -> bigint[], DateTime keeps its time).
                    result[index++] = new NpgsqlParameter(parameter.ParameterName, parameter.Value);
                    continue;
                }
                var sqlParameter = new NpgsqlParameter();
                sqlParameter.ParameterName = parameter.ParameterName;
                sqlParameter.Size = parameter.Size;
                sqlParameter.Value = parameter.Value;
                sqlParameter.DbType = parameter.DbType;
                sqlParameter.Direction = parameter.Direction;
                if (parameter.IsJson)
                {
                    sqlParameter.NpgsqlDbType = NpgsqlDbType.Json;
                }
                if (parameter.IsArray)
                {
                    Array(parameter, sqlParameter);
                }
                if (sqlParameter.Direction == 0)
                {
                    sqlParameter.Direction = ParameterDirection.Input;
                }
                result[index] = sqlParameter;
                if (sqlParameter.Direction.IsIn(ParameterDirection.Output, ParameterDirection.InputOutput, ParameterDirection.ReturnValue))
                {
                    if (this.OutputParameters == null) this.OutputParameters = new List<IDataParameter>();
                    this.OutputParameters.RemoveAll(it => it.ParameterName == sqlParameter.ParameterName);
                    this.OutputParameters.Add(sqlParameter);
                }
                if (isVarchar && sqlParameter.DbType == System.Data.DbType.String)
                {
                    sqlParameter.DbType = System.Data.DbType.AnsiString;
                }
                else if (sqlParameter.Value is DateTime && sqlParameter.DbType == System.Data.DbType.AnsiString)
                {
                    sqlParameter.DbType = System.Data.DbType.DateTime;
                }
                ++index;
                if (parameter.CustomDbType != null&& parameter.CustomDbType is NpgsqlDbType)
                {
                    sqlParameter.NpgsqlDbType =((NpgsqlDbType)parameter.CustomDbType);
                }
                else
                {
                    switch (parameter.Value)
                    {
                        case NpgsqlBox b: sqlParameter.NpgsqlDbType = NpgsqlDbType.Box; break;
                        case NpgsqlCircle c: sqlParameter.NpgsqlDbType = NpgsqlDbType.Circle; break;
                        case NpgsqlLine l: sqlParameter.NpgsqlDbType = NpgsqlDbType.Line; break;
                        case NpgsqlLSeg s: sqlParameter.NpgsqlDbType = NpgsqlDbType.LSeg; break;
                        case NpgsqlPath p: sqlParameter.NpgsqlDbType = NpgsqlDbType.Path; break;
                        case NpgsqlPoint p: sqlParameter.NpgsqlDbType = NpgsqlDbType.Point; break;
                        case NpgsqlPolygon p: sqlParameter.NpgsqlDbType = NpgsqlDbType.Polygon; break;
                        default: break;
                    }
                }
            }
            return result;
        }

        //private static void ConvertUNumber(SugarParameter parameter)
        //{
        //    if (parameter.DbType == System.Data.DbType.UInt32)
        //    {
        //        parameter.DbType = System.Data.DbType.Int32;
        //    }
        //    else if (parameter.DbType == System.Data.DbType.UInt64)
        //    {
        //        parameter.DbType = System.Data.DbType.UInt64;
        //    }
        //}

        /// <summary>ANY(@ids), ALL(@ids), SOME(@ids), unnest(@ids), with or without a cast: every use of the parameter is an array operand.</summary>
        protected override bool IsArrayOperand(string sql, SugarParameter parameter)
        {
            if (!IsArrayValue(parameter.Value) || string.IsNullOrEmpty(sql) || string.IsNullOrEmpty(parameter.ParameterName))
                return false;
            var name = "[@:]" + Regex.Escape(parameter.ParameterName.TrimStart('@', ':')) + @"(?!\w)";
            var asArray = Regex.Matches(sql, @"\b(?:ANY|ALL|SOME|UNNEST)\s*\(\s*" + name, RegexOptions.IgnoreCase).Count;
            return asArray > 0 && asArray == Regex.Matches(sql, name, RegexOptions.IgnoreCase).Count;
        }

        private static bool IsArrayValue(object value)
        {
            var type = value?.GetType();
            if (type == null || type == UtilConstants.ByteArrayType)
                return false;
            var element = type.IsArray ? type.GetElementType()
                : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0]
                : null;
            return element != null && !(Nullable.GetUnderlyingType(element) ?? element).IsEnum;
        }

        private static void Array(SugarParameter parameter, NpgsqlParameter sqlParameter)
        {
            //    sqlParameter.Value = this.Context.Utilities.SerializeObject(sqlParameter.Value);
            var type = sqlParameter.Value.GetType();
            if (ArrayMapping.ContainsKey(type))
            {
                sqlParameter.NpgsqlDbType = ArrayMapping[type] | NpgsqlDbType.Array;
            }
            else if (type == DBNull.Value.GetType())
            {
                DbNullParametrerArray(parameter, sqlParameter);

            }
            else
            {
                Check.Exception(true, sqlParameter.Value.GetType().Name + " No Support");
            }
        }

        private static void DbNullParametrerArray(SugarParameter parameter, NpgsqlParameter sqlParameter)
        {
            if (parameter.DbType.IsIn(System.Data.DbType.Int32))
            {
                sqlParameter.NpgsqlDbType = NpgsqlDbType.Integer | NpgsqlDbType.Array;
            }
            else if (parameter.DbType.IsIn(System.Data.DbType.Int16))
            {
                sqlParameter.NpgsqlDbType = NpgsqlDbType.Smallint | NpgsqlDbType.Array;
            }
            else if (parameter.DbType.IsIn(System.Data.DbType.Int64))
            {
                sqlParameter.NpgsqlDbType = NpgsqlDbType.Bigint | NpgsqlDbType.Array;
            }
            else if (parameter.DbType.IsIn(System.Data.DbType.Guid))
            {
                sqlParameter.NpgsqlDbType = NpgsqlDbType.Uuid | NpgsqlDbType.Array;
            }
            else
            {
                sqlParameter.NpgsqlDbType = NpgsqlDbType.Text | NpgsqlDbType.Array;
            }
        }

        private static void UNumber(SugarParameter parameter)
        {
            var isNull = parameter.Value == null || parameter.Value == DBNull.Value;
            if (parameter.DbType == System.Data.DbType.UInt16)
            {
                parameter.DbType = System.Data.DbType.Int16;
                if (!isNull) parameter.Value = Convert.ToInt16(parameter.Value);
            }
            else if (parameter.DbType == System.Data.DbType.UInt32)
            {
                parameter.DbType = System.Data.DbType.Int32;
                if (!isNull) parameter.Value = Convert.ToInt32(parameter.Value);
            }
            else if (parameter.DbType == System.Data.DbType.UInt64)
            {
                parameter.DbType = System.Data.DbType.Int64;
                if (!isNull) parameter.Value = Convert.ToInt64(parameter.Value);
            }
            if (parameter.Value is uint)
            {
                parameter.Value = Convert.ToInt32(parameter.Value);
            }
            else if (parameter.Value is ulong)
            {
                parameter.Value = Convert.ToInt64(parameter.Value);
            }
        }
        public override Action<SqlSugarException> ErrorEvent => it =>
        {
            if (base.ErrorEvent != null)
            {
                base.ErrorEvent(it);
            }
            if (it.Message != null && it.Message.StartsWith("42883: function uuid_generate_v4() does not exist"))
            {
                Check.ExceptionEasy(it.Message, $"使用uuid_generate_v4()函数需要创建 CREATE EXTENSION IF NOT EXISTS pgcrypto;CREATE EXTENSION IF NOT EXISTS \"uuid-ossp\" ");
            }
        };

        static readonly Dictionary<Type, NpgsqlDbType> ArrayMapping = new Dictionary<Type, NpgsqlDbType>()
        {
            { typeof(int[]),NpgsqlDbType.Integer},
            { typeof(short[]),NpgsqlDbType.Smallint},
            { typeof(long[]),NpgsqlDbType.Bigint},
            { typeof(decimal[]),NpgsqlDbType.Numeric},
            { typeof(double[]),NpgsqlDbType.Double},
            { typeof(char[]),NpgsqlDbType.Text},
            { typeof(byte[]),NpgsqlDbType.Bytea},
            { typeof(bool[]),NpgsqlDbType.Boolean},
            {typeof(DateTime[]),NpgsqlDbType.Date},
            {typeof(float[]),NpgsqlDbType.Real},
            {typeof(Guid[]),NpgsqlDbType.Uuid},


            { typeof(int?[]),NpgsqlDbType.Integer},
            { typeof(short?[]),NpgsqlDbType.Smallint},
            { typeof(long?[]),NpgsqlDbType.Bigint},
            { typeof(decimal?[]),NpgsqlDbType.Numeric},
            { typeof(double?[]),NpgsqlDbType.Double},
            { typeof(char?[]),NpgsqlDbType.Text},
            { typeof(byte?[]),NpgsqlDbType.Bytea},
            { typeof(bool?[]),NpgsqlDbType.Boolean},
            {typeof(DateTime?[]),NpgsqlDbType.Date},
            {typeof(Guid?[]),NpgsqlDbType.Uuid},


             { typeof(string[]), NpgsqlDbType.Text},
             {typeof(float?[]),NpgsqlDbType.Real},
        };
    }
}

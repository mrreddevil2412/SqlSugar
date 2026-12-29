using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SqlSugar
{
    public class MappingTableList : List<MappingTable>
    {
        public void Add(string entityName, string dbTableName)
        {
            this.RemoveAll(it => it.EntityName.Equals(entityName, StringComparison.CurrentCultureIgnoreCase));
            this.Add(new MappingTable() { EntityName = entityName, DbTableName = dbTableName });
        }
        public void Add(string entityName, string dbTableName, string dbTableShortName)
        {
            this.RemoveAll(it => it.EntityName.Equals(entityName, StringComparison.CurrentCultureIgnoreCase));
            this.Add(new MappingTable() { EntityName = entityName, DbTableName = dbTableName, DbShortTaleName = dbTableShortName });
        }
        public new void Clear()
        {
            this.RemoveAll(it => true);
        }
    }

    public class IgnoreColumnList : List<IgnoreColumn>
    {
        public void Add(string propertyName, string EntityName)
        {
            this.RemoveAll(it => it.EntityName == EntityName && it.PropertyName.Equals(propertyName, StringComparison.CurrentCultureIgnoreCase));
            this.Add(new IgnoreColumn() { PropertyName = propertyName, EntityName = EntityName });
        }

        public new void Clear()
        {
            this.RemoveAll(it => true);
        }
    }

    public class MappingColumnList : List<MappingColumn>
    {
        public void Add(string propertyName, string dbColumnName, string entityName)
        {
            this.RemoveAll(it => it.EntityName == entityName && it.PropertyName.Equals(propertyName, StringComparison.CurrentCultureIgnoreCase));
            this.Add(new MappingColumn() { PropertyName = propertyName, DbColumnName = dbColumnName, EntityName = entityName });
            _version++;
        }
        public new void Clear()
        {
            this.RemoveAll(it => true);
            _version++;
        }

        // doji patch (sqlsugar-mapping-column-index): chỉ mục (entity, property) thay cho FirstOrDefault quét cả danh sách
        // ở mỗi tên cột. Danh sách nở theo InitMappingInfo (mọi cột của mọi entity đã dùng trong client), nên quét tuyến tính
        // là O(cột × mapping) mỗi câu SQL — chiếm ~1/3 CPU managed của pod Admin dưới tải (profile 06/12/2026).
        // Dựng lại khi _version (Add/Clear của lớp này) hoặc Count đổi; List.Add/Remove gốc gọi thẳng chỉ bắt được qua Count.
        // So khớp OrdinalIgnoreCase thay CurrentCultureIgnoreCase: tên entity/property là định danh C# ASCII, hai cách cho cùng
        // kết quả; comparer theo culture còn không cố định được vì culture đổi theo request. Trùng khoá: phần tử ĐẦU thắng như FirstOrDefault.
        private int _version;
        private Dictionary<string, Dictionary<string, MappingColumn>> _index;
        private int _indexVersion = -1;
        private int _indexCount = -1;

        /// <summary>Mapping của (entityName, propertyName), không phân biệt hoa thường; null khi không có.</summary>
        public MappingColumn FindColumn(string entityName, string propertyName)
        {
            if (entityName == null || propertyName == null)
                return null;
            Dictionary<string, MappingColumn> columns;
            MappingColumn result;
            return GetIndex().TryGetValue(entityName, out columns) && columns.TryGetValue(propertyName, out result) ? result : null;
        }

        private Dictionary<string, Dictionary<string, MappingColumn>> GetIndex()
        {
            var index = _index;
            if (index != null && _indexVersion == _version && _indexCount == this.Count)
                return index;
            var version = _version;
            var count = this.Count;
            index = new Dictionary<string, Dictionary<string, MappingColumn>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in this.ToArray())
            {
                if (item?.EntityName == null || item.PropertyName == null)
                    continue;
                Dictionary<string, MappingColumn> columns;
                if (!index.TryGetValue(item.EntityName, out columns))
                {
                    columns = new Dictionary<string, MappingColumn>(StringComparer.OrdinalIgnoreCase);
                    index.Add(item.EntityName, columns);
                }
                columns.TryAdd(item.PropertyName, item);
            }
            // Gán chỉ mục mới rồi mới gán version: người đọc song song thấy chỉ mục cũ hoặc mới, không thấy chỉ mục đang dựng.
            _index = index;
            _indexCount = count;
            _indexVersion = version;
            return index;
        }
    }


    public class QueueList : List<QueueItem>
    {
        public void Add(string sql, SugarParameter[] parameters)
        {
            this.Add(new QueueItem() { Sql = sql, Parameters = parameters });
        }
        public void Add(string sql, List<SugarParameter> parameters)
        {
            if (parameters == null)
                parameters = new List<SugarParameter>();
            this.Add(new QueueItem() { Sql = sql, Parameters = parameters.ToArray() });
        }
        public new void Clear()
        {
            this.RemoveAll(it => true);
        }
    }
}

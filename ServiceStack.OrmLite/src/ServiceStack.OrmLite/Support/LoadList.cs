using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ServiceStack.Text;

namespace ServiceStack.OrmLite.Support
{
    internal abstract class LoadList<Into, From>
    {
        protected IDbCommand dbCmd;
        protected SqlExpression<From> q;

        protected IOrmLiteDialectProvider dialectProvider;
        protected List<Into> parentResults;
        protected ModelDefinition modelDef;
        protected FieldDefinition[] fieldDefs;
        // SQL of the parent query's ids, which references the params in subSqlParams
        protected string subSql;
        protected List<IDbDataParameter> subSqlParams;

        public FieldDefinition[] FieldDefs => fieldDefs;

        public List<Into> ParentResults => parentResults;

        protected LoadList(IDbCommand dbCmd, SqlExpression<From> q)
        {
            dialectProvider = dbCmd.GetDialectProvider();

            if (q == null)
                q = dbCmd.CreateQuery<From>();

            this.dbCmd = dbCmd;
            this.q = q;

            //Use .Clone() to prevent SqlExpressionSelectFilter from adding params to original query
            var parentQ = q.Clone();
            var sql = parentQ.SelectInto<Into>(QueryType.Select);
            parentResults = dbCmd.ExprConvertToList<Into>(sql, parentQ.Params, onlyFields:q.OnlyFields);

            modelDef = ModelDefinition<Into>.Definition;
            fieldDefs = modelDef.ReferenceFieldDefinitionsArray;

            var subQ = q.Clone();
            subSql = dialectProvider.GetLoadChildrenSubSelect(subQ);
            subSqlParams = subQ.Params;
        }

        protected string GetRefListSql(ModelDefinition refModelDef, FieldDefinition refField)
        {
            dbCmd.SetParameters(subSqlParams); // before AddFilterCondition() which adds its own params
            var sqlRef = $"SELECT {dialectProvider.GetColumnNames(refModelDef)} " +
                         $"FROM {dialectProvider.GetQuotedTableName(refModelDef)} " +
                         $"WHERE {dialectProvider.GetQuotedColumnName(refField)} " +
                         $"IN ({subSql})";
            sqlRef = dbCmd.AddFilterCondition(refModelDef.ModelType, sqlRef);

            if (OrmLiteConfig.LoadReferenceSelectFilter != null)
                sqlRef = OrmLiteConfig.LoadReferenceSelectFilter(refModelDef.ModelType, sqlRef);

            return sqlRef;
        }

        protected void SetListChildResults(FieldDefinition fieldDef, Type refType, IList childResults, FieldDefinition refField)
        {
            var map = new Dictionary<object, List<object>>();
            List<object> refValues;

            foreach (var result in childResults)
            {
                var refValue = refField.GetValue(result);
                if (!map.TryGetValue(refValue, out refValues))
                {
                    map[refValue] = refValues = new List<object>();
                }
                refValues.Add(result);
            }

            var untypedApi = dbCmd.CreateTypedApi(refType);
            foreach (var result in parentResults)
            {
                var pkValue = modelDef.PrimaryKey.GetValue(result);
                if (map.TryGetValue(pkValue, out refValues))
                {
                    var castResults = untypedApi.Cast(refValues);
                    fieldDef.SetValue(result, castResults);
                }
            }
        }

        protected string GetRefSelfSql(ModelDefinition modelDef, FieldDefinition refSelf, ModelDefinition refModelDef, FieldDefinition refId)
        {
            var refQ = q.Clone();
            var sqlRef = dialectProvider.GetRefSelfSql(refQ, modelDef, refSelf, refModelDef, refId);
            dbCmd.SetParameters(refQ.Params);
            return dbCmd.AddFilterCondition(refModelDef.ModelType, sqlRef);
        }

        protected string GetRefFieldSql(ModelDefinition refModelDef, FieldDefinition refField)
        {
            dbCmd.SetParameters(subSqlParams);
            return dbCmd.AddFilterCondition(refModelDef.ModelType,
                dialectProvider.GetRefFieldSql(subSql, refModelDef, refField));
        }

        protected string GetFieldReferenceSql(FieldDefinition fieldDef, FieldReference fieldRef)
        {
            dbCmd.SetParameters(subSqlParams);
            return dbCmd.AddFilterCondition(fieldRef.RefModel,
                dialectProvider.GetFieldReferenceSql(GetFieldReferenceSubSql(fieldRef), fieldDef, fieldRef));
        }

        // GetFieldReferenceSql() replaces the columns selected in the sub select, which isn't valid for queries with
        // limits that use TOP or are wrapped in another query, so select from the rows matching their ids instead
        private string GetFieldReferenceSubSql(FieldReference fieldRef)
        {
            var fromDef = q.ModelDef;
            var hasLimit = q.Rows != null || q.Offset != null;
            if (!hasLimit || fromDef.FieldDefinitions.All(x => x.FieldName != fieldRef.RefIdFieldDef.FieldName))
                return subSql;

            var pk = dialectProvider.GetQuotedColumnName(fromDef.PrimaryKey);
            return $"SELECT {pk} FROM {dialectProvider.GetQuotedTableName(fromDef)} WHERE {pk} IN ({subSql})";
        }

        protected Dictionary<object, object> CreateRefMap()
        {
            return OrmLiteConfig.IsCaseInsensitive
                ? new Dictionary<object, object>(CaseInsensitiveObjectComparer.Instance)
                : new Dictionary<object, object>(); 
        }

        public class CaseInsensitiveObjectComparer : IEqualityComparer<object>
        {
            public static CaseInsensitiveObjectComparer Instance = new();

            public new bool Equals(object x, object y)
            {
                if (x == null && y == null) return true;
                if (x == null || y == null) return false;

                return x is string xStr && y is string yStr
                    ? xStr.Equals(yStr, StringComparison.OrdinalIgnoreCase)
                    : x.Equals(y);
            }

            public int GetHashCode(object obj)
            {
                var str = obj as string;
                return str?.ToUpper().GetHashCode() ?? obj.GetHashCode();
            }
        }

        protected void SetRefSelfChildResults(FieldDefinition fieldDef, ModelDefinition refModelDef, FieldDefinition refSelf, IList childResults, FieldDefinition refId)
        {
            var map = CreateRefMap();

            foreach (var result in childResults)
            {
                var pkValue = refId.GetValue(result);
                map[pkValue] = result;
            }

            foreach (var result in parentResults)
            {
                var fkValue = refSelf.GetValue(result);
                if (fkValue != null && map.TryGetValue(fkValue, out var childResult))
                {
                    fieldDef.SetValue(result, childResult);
                }
            }
        }

        protected void SetRefFieldChildResults(FieldDefinition fieldDef, FieldDefinition refField, IList childResults)
        {
            var map = CreateRefMap();

            foreach (var result in childResults)
            {
                var refValue = refField.GetValue(result);
                map[refValue] = result;
            }

            foreach (var result in parentResults)
            {
                var pkValue = modelDef.PrimaryKey.GetValue(result);
                if (map.TryGetValue(pkValue, out var childResult))
                {
                    fieldDef.SetValue(result, childResult);
                }
            }
        }

        protected void SetFieldReferenceChildResults(FieldDefinition fieldDef, FieldReference fieldRef, IList childResults)
        {
            var map = CreateRefMap();

            var refField = fieldRef.RefModelDef.PrimaryKey;
            foreach (var result in childResults)
            {
                var refValue = refField.GetValue(result);
                var refFieldValue = fieldRef.RefFieldDef.GetValue(result);
                map[refValue] = refFieldValue;
            }

            foreach (var result in parentResults)
            {
                var fkValue = fieldRef.RefIdFieldDef.GetValue(result);
                if (map.TryGetValue(fkValue, out var childResult))
                {
                    fieldDef.SetValue(result, childResult);
                }
            }
        }
    }

    internal class LoadListSync<Into, From> : LoadList<Into, From>
    {
        public LoadListSync(IDbCommand dbCmd, SqlExpression<From> q) : base(dbCmd, q) {}

        public void SetRefFieldList(FieldDefinition fieldDef, Type refType)
        {
            var refModelDef = refType.GetModelDefinition();
            var refField = modelDef.GetRefFieldDef(refModelDef, refType);

            var sqlRef = GetRefListSql(refModelDef, refField);

            var childResults = dbCmd.ConvertToList(refType, sqlRef);

            SetListChildResults(fieldDef, refType, childResults, refField);
        }

        public void SetRefField(FieldDefinition fieldDef, Type refType)
        {
            var refModelDef = refType.GetModelDefinition();

            var refSelf = modelDef.GetSelfRefFieldDefIfExists(refModelDef, fieldDef);
            var refField = refSelf == null
                ? modelDef.GetRefFieldDef(refModelDef, refType)
                : modelDef.GetRefFieldDefIfExists(refModelDef);

            if (refSelf != null)
            {
                var refId = fieldDef.ReferenceRefId != null
                    ? refModelDef.GetFieldDefinition(fieldDef.ReferenceRefId)
                        ?? throw new NotSupportedException($"{fieldDef.ReferenceRefId} is not a property of {refModelDef.Name}")
                    : refModelDef.PrimaryKey;
                var sqlRef = GetRefSelfSql(modelDef, refSelf, refModelDef, refId);
                var childResults = dbCmd.ConvertToList(refType, sqlRef);
                SetRefSelfChildResults(fieldDef, refModelDef, refSelf, childResults, refId);
            }
            else if (refField != null)
            {
                var sqlRef = GetRefFieldSql(refModelDef, refField);
                var childResults = dbCmd.ConvertToList(refType, sqlRef);
                SetRefFieldChildResults(fieldDef, refField, childResults);
            }
        }

        public void SetFieldReference(FieldDefinition fieldDef, FieldReference fieldRef)
        {
            var sqlRef = GetFieldReferenceSql(fieldDef, fieldRef);
            var childResults = dbCmd.ConvertToList(fieldRef.RefModel, sqlRef);
            SetFieldReferenceChildResults(fieldDef, fieldRef, childResults);
        }
    }

    internal class LoadListAsync<Into, From> : LoadList<Into, From>
    {
        public LoadListAsync(IDbCommand dbCmd, SqlExpression<From> expr) : base(dbCmd, expr) { }

        public async Task SetRefFieldListAsync(FieldDefinition fieldDef, Type refType, CancellationToken token)
        {
            var refModelDef = refType.GetModelDefinition();
            var refField = modelDef.GetRefFieldDef(refModelDef, refType);

            var sqlRef = GetRefListSql(refModelDef, refField);

            var childResults = await dbCmd.ConvertToListAsync(refType, sqlRef, token).ConfigAwait();

            SetListChildResults(fieldDef, refType, childResults, refField);
        }

        public async Task SetRefFieldAsync(FieldDefinition fieldDef, Type refType, CancellationToken token)
        {
            var refModelDef = refType.GetModelDefinition();
            var refSelf = modelDef.GetSelfRefFieldDefIfExists(refModelDef, fieldDef);
            var refField = refSelf == null
                ? modelDef.GetRefFieldDef(refModelDef, refType)
                : modelDef.GetRefFieldDefIfExists(refModelDef);

            if (refSelf != null)
            {
                var refId = fieldDef.ReferenceRefId != null
                    ? refModelDef.GetFieldDefinition(fieldDef.ReferenceRefId)
                      ?? throw new NotSupportedException($"{fieldDef.ReferenceRefId} is not a property of {refModelDef.Name}")
                    : refModelDef.PrimaryKey;
                var sqlRef = GetRefSelfSql(modelDef, refSelf, refModelDef, refId);
                var childResults = await dbCmd.ConvertToListAsync(refType, sqlRef, token).ConfigAwait();
                SetRefSelfChildResults(fieldDef, refModelDef, refSelf, childResults, refId);
            }
            else if (refField != null)
            {
                var sqlRef = GetRefFieldSql(refModelDef, refField);
                var childResults = await dbCmd.ConvertToListAsync(refType, sqlRef, token).ConfigAwait();
                SetRefFieldChildResults(fieldDef, refField, childResults);
            }
        }

        public async Task SetFieldReferenceAsync(FieldDefinition fieldDef, FieldReference fieldRef, CancellationToken token)
        {
            var sqlRef = GetFieldReferenceSql(fieldDef, fieldRef);
            var childResults = await dbCmd.ConvertToListAsync(fieldRef.RefModel, sqlRef, token).ConfigAwait();
            SetFieldReferenceChildResults(fieldDef, fieldRef, childResults);
        }
    }
}
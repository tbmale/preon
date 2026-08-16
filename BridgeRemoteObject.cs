using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MessagePack;

namespace Preon
{
    /// <summary>
    /// The generic reflection bridge. JavaScript sends a method name + arguments; this
    /// class resolves CLR types, constructors, methods, properties and fields and
    /// executes them. Object instances that cannot be serialized back to JS are stored
    /// in <see cref="_instances"/> keyed by a GUID; the GUID is returned as the
    /// "object id" and used in subsequent calls (wion's <c>asobject</c> model).
    ///
    /// Thread-safety: WebUI invokes the bound callback concurrently on its worker
    /// threads, so the instance and assembly maps are <see cref="ConcurrentDictionary"/>.
    /// </summary>
    public class BridgeRemoteObject
    {
        private readonly ConcurrentDictionary<Guid, object> _instances =
            new ConcurrentDictionary<Guid, object>();
        private readonly ConcurrentDictionary<string, Assembly> _assemblies =
            new ConcurrentDictionary<string, Assembly>();

        /// <summary>The command-line arguments passed to the preon executable.</summary>
        public string[] Arguments => Environment.GetCommandLineArgs();

        // ------------------------------------------------------------------ entry points

        public string InvokeStatic(string assname, string classname, string methodname, object[] paras, bool asobject = false)
        {
            Type t = ResolveType(assname, classname);
            if (t == null)
                return new ResultValue($"Class {classname} not found.").Msgpack;

            object[] realparas = ResolveArguments(paras);

            MethodInfo m = MatchMethod(t, methodname, paras, BindingFlags.Public | BindingFlags.Static);
            if (m == null)
                return new ResultValue($"Static method {methodname} not found.").Msgpack;

            try
            {
                object[] coerced = CoerceValues(m.GetParameters(), realparas);
                object res = m.Invoke(null, coerced);
                CommitByRefResults(m, paras, coerced);
                return PackResult(res, asobject);
            }
            catch (Exception ex)
            {
                return ErrorMsgpack(ex);
            }
        }

        public string CreateObject(string assname, string classname, object[] paras)
        {
            Type t = ResolveType(assname, classname);
            if (t == null)
                return new ResultValue($"Class {classname} not found.").Msgpack;

            object[] realparas = ResolveArguments(paras);

            ConstructorInfo ctor = t.GetConstructors()
                .Where(c => c.GetParameters().Length == paras.Length)
                .FirstOrDefault(c => ParametersMatch(c.GetParameters(), realparas));

            if (ctor == null)
                return new ResultValue("Constructor not found for given parameters.").Msgpack;

            try
            {
                object[] coerced = CoerceValues(ctor.GetParameters(), realparas);
                object instance = ctor.Invoke(coerced);
                Guid uuid = Guid.NewGuid();
                _instances[uuid] = instance;
                return new ResultValue { error = false, value = uuid.ToString("X").ToUpper() }.Msgpack;
            }
            catch (Exception ex)
            {
                return ErrorMsgpack(ex);
            }
        }

        public string InvokeObject(string objectname, string methodname, object[] paras, bool asobject = false)
        {
            object obj = ResolveInstance(objectname);
            if (obj == null)
                return new ResultValue($"Object {objectname} does not exist.").Msgpack;

            Type t = obj.GetType();
            object[] realparas = ResolveArguments(paras);

            MethodInfo m = MatchMethod(t, methodname, paras, BindingFlags.Public | BindingFlags.Instance);
            if (m == null)
                return new ResultValue($"Method {methodname} not found.").Msgpack;

            try
            {
                object[] coerced = CoerceValues(m.GetParameters(), realparas);
                object res = m.Invoke(obj, coerced);
                CommitByRefResults(m, paras, coerced);
                return PackResult(res, asobject);
            }
            catch (Exception ex)
            {
                return ErrorMsgpack(ex);
            }
        }

        public string GetObjectProperty(string assname, string objectname, string propname, bool asobject = false)
        {
            Type t;
            object obj;

            if (TryParseGuid(objectname, out Guid objectkey) && _instances.TryGetValue(objectkey, out obj))
            {
                t = obj.GetType();
            }
            else
            {
                t = ResolveType(assname, objectname);
                if (t == null)
                    return new ResultValue($"Class {objectname} not found.").Msgpack;
                obj = null; // static member access
            }

            MemberInfo member = FindMember(t, propname, obj == null
                ? BindingFlags.Public | BindingFlags.Static
                : BindingFlags.Public | BindingFlags.Instance);

            if (member == null)
                return new ResultValue($"Member {propname} not found.").Msgpack;

            try
            {
                object res = member is PropertyInfo p ? p.GetValue(obj) : ((FieldInfo)member).GetValue(obj);
                return PackResult(res, asobject);
            }
            catch (Exception ex)
            {
                return ErrorMsgpack(ex);
            }
        }

        public string SetObjectProperty(string assname, string objectname, string propname, object value)
        {
            Type t;
            object obj;

            if (TryParseGuid(objectname, out Guid objectkey) && _instances.TryGetValue(objectkey, out obj))
            {
                t = obj.GetType();
            }
            else
            {
                t = ResolveType(assname, objectname);
                if (t == null)
                    return new ResultValue($"Class {objectname} not found.").Msgpack;
                obj = null;
            }

            MemberInfo member = FindMember(t, propname, obj == null
                ? BindingFlags.Public | BindingFlags.Static
                : BindingFlags.Public | BindingFlags.Instance);

            if (member == null)
                return new ResultValue($"Member {propname} not found.").Msgpack;

            // A GUID-typed value refers to another stored instance.
            object valueobj = (value is string vs && TryParseGuid(vs, out Guid vk) && _instances.TryGetValue(vk, out object vo))
                ? vo
                : value;

            try
            {
                if (member is PropertyInfo p)
                    p.SetValue(obj, valueobj);
                else
                    ((FieldInfo)member).SetValue(obj, valueobj);
                return new ResultValue { value = "", error = false }.Msgpack;
            }
            catch (Exception ex)
            {
                return ErrorMsgpack(ex);
            }
        }

        public string Remove(string objectname)
        {
            if (!TryParseGuid(objectname, out Guid objectkey) || !_instances.TryRemove(objectkey, out _))
                return new ResultValue($"Object {objectname} does not exist.").Msgpack;
            return new ResultValue { error = false }.Msgpack;
        }

        public string LoadDll(string dllname)
        {
            try
            {
                Assembly ass;
                Assembly thisassy = Assembly.GetExecutingAssembly();

                if (Array.IndexOf(thisassy.GetManifestResourceNames(), dllname) > -1)
                {
                    using (Stream stream = thisassy.GetManifestResourceStream(dllname))
                    {
                        byte[] data = new byte[stream.Length];
                        int read = 0;
                        while (read < data.Length)
                            read += stream.Read(data, read, data.Length - read);
                        ass = Assembly.Load(data);
                    }
                }
                else if (!File.Exists(dllname))
                {
                    return new ResultValue($"{dllname} does not exist.").Msgpack;
                }
                else
                {
                    ass = Assembly.LoadFile(dllname);
                }

                _assemblies[ass.FullName] = ass;
                return new ResultValue { error = false, value = ass.FullName }.Msgpack;
            }
            catch (Exception ex)
            {
                return ErrorMsgpack(ex);
            }
        }

        public string ReadResource(string name, string assname = null)
        {
            try
            {
                Assembly ass = ResolveAssembly(assname);
                if (Array.IndexOf(ass.GetManifestResourceNames(), name) > -1)
                {
                    using (Stream stream = ass.GetManifestResourceStream(name))
                    {
                        byte[] data = new byte[stream.Length];
                        int read = 0;
                        while (read < data.Length)
                            read += stream.Read(data, read, data.Length - read);
                        return new ResultValue { error = false, value = data }.Msgpack;
                    }
                }
                return new ResultValue($"{name} resource not found.").Msgpack;
            }
            catch (Exception ex)
            {
                return ErrorMsgpack(ex);
            }
        }

        public string ExtractResource(string name, string path, string assname = null)
        {
            try
            {
                Assembly ass = ResolveAssembly(assname);
                if (Array.IndexOf(ass.GetManifestResourceNames(), name) > -1)
                {
                    using (Stream stream = ass.GetManifestResourceStream(name))
                    {
                        byte[] data = new byte[stream.Length];
                        int read = 0;
                        while (read < data.Length)
                            read += stream.Read(data, read, data.Length - read);
                        File.WriteAllBytes(path, data);
                    }
                    return new ResultValue { error = false, value = path }.Msgpack;
                }
                return new ResultValue($"{name} resource not found.").Msgpack;
            }
            catch (Exception ex)
            {
                return ErrorMsgpack(ex);
            }
        }

        // ------------------------------------------------------------------ helpers

        private Type ResolveType(string assname, string classname)
        {
            if (string.IsNullOrEmpty(assname))
                return Type.GetType(classname);

            if (!_assemblies.TryGetValue(assname, out Assembly ass))
                return null;
            return ass.GetType(classname);
        }

        private Assembly ResolveAssembly(string assname)
        {
            if (string.IsNullOrEmpty(assname))
                return Assembly.GetExecutingAssembly();
            return _assemblies.TryGetValue(assname, out Assembly ass)
                ? ass
                : Assembly.GetExecutingAssembly();
        }

        private object ResolveInstance(string objectname)
        {
            return TryParseGuid(objectname, out Guid objectkey) && _instances.TryGetValue(objectkey, out object obj)
                ? obj
                : null;
        }

        private static bool TryParseGuid(string s, out Guid guid)
        {
            return Guid.TryParse(s, out guid);
        }

        /// <summary>
        /// Resolves GUID references to stored instances and coerces homogeneous
        /// <c>object[]</c> arguments into strongly-typed arrays, mirroring wion's
        /// behaviour so reflection finds the right overload.
        /// </summary>
        private object[] ResolveArguments(object[] paras)
        {
            var resolved = new object[paras.Length];
            for (int i = 0; i < paras.Length; i++)
            {
                object p = paras[i];
                if (p == null) { resolved[i] = null; continue; }

                if (p is string s && TryParseGuid(s, out Guid guid) && _instances.TryGetValue(guid, out object inst))
                {
                    resolved[i] = inst;
                    continue;
                }

                if (p is object[] arr)
                {
                    object[] mapped = arr
                        .Select(o => (o is string os && TryParseGuid(os, out Guid g) && _instances.TryGetValue(g, out object v)) ? v : o)
                        .ToArray();
                    resolved[i] = ToTypedArray(mapped);
                    continue;
                }

                resolved[i] = p;
            }
            return resolved;
        }

        private static object ToTypedArray(object[] values)
        {
            if (values.Length == 0)
                return values;

            IEnumerable<Type> types = values.Select(o => o == null ? typeof(object) : o.GetType()).Distinct();
            if (types.Count() != 1)
                return values;

            Type elementType = types.First();
            Array temp = Array.CreateInstance(elementType, values.Length);
            Array.Copy(values, temp, values.Length);
            return temp;
        }

        private static MethodInfo MatchMethod(Type t, string methodname, object[] originalParas, BindingFlags flags)
        {
            foreach (MethodInfo mth in t.GetMethods(flags).Where(mi => mi.Name == methodname && mi.GetParameters().Length == originalParas.Length))
            {
                if (ParametersMatch(mth.GetParameters(), originalParas))
                    return mth;
            }
            return null;
        }

        /// <summary>
        /// Checks whether the already-resolved argument values can be passed to the
        /// given parameter types, performing enum and numeric conversions when needed.
        /// Unlike wion, this also coerces primitives (e.g. MessagePack <c>long</c> to a
        /// CLR <c>int</c> parameter), making JS numbers work across numeric types.
        /// </summary>
        private static bool ParametersMatch(ParameterInfo[] mthparas, object[] realparas)
        {
            for (int i = 0; i < mthparas.Length; i++)
            {
                Type expected = mthparas[i].ParameterType;
                if (expected.IsByRef)
                    expected = expected.GetElementType();

                object actual = realparas[i];
                if (actual == null)
                    continue;

                if (expected.IsAssignableFrom(actual.GetType()))
                    continue;

                if (expected.IsEnum)
                    continue; // converted later by CoerceValue during resolve? see note below

                if (IsNumeric(actual) && IsNumericType(expected))
                    continue;

                return false;
            }
            return true;
        }

        /// <summary>
        /// Rewrites already-resolved values to exactly match the final parameter types
        /// (enum parse, numeric coercion). Called after an overload is chosen, before
        /// invoking. This replaces wion's in-loop mutation with a post-match pass.
        /// </summary>
        private static object[] CoerceValues(ParameterInfo[] mthparas, object[] realparas)
        {
            var coerced = new object[realparas.Length];
            for (int i = 0; i < realparas.Length; i++)
            {
                object actual = realparas[i];
                if (actual == null) { coerced[i] = null; continue; }

                Type expected = mthparas[i].ParameterType;
                if (expected.IsByRef)
                    expected = expected.GetElementType();

                Type actualType = actual.GetType();
                if (expected.IsAssignableFrom(actualType))
                {
                    coerced[i] = actual;
                }
                else if (expected.IsEnum)
                {
                    coerced[i] = actualType == typeof(string)
                        ? Enum.Parse(expected, (string)actual)
                        : Enum.ToObject(expected, actual);
                }
                else if (IsNumeric(actual) && IsNumericType(expected))
                {
                    coerced[i] = Convert.ChangeType(actual, expected, System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                {
                    coerced[i] = actual;
                }
            }
            return coerced;
        }

        private static MemberInfo FindMember(Type t, string name, BindingFlags flags)
        {
            PropertyInfo p = t.GetProperty(name, flags);
            if (p != null) return p;
            return t.GetField(name, flags);
        }

        /// <summary>
        /// Copies <c>ref</c>/<c>out</c> parameter values back into the stored instances
        /// referenced by their GUID placeholders (wion semantics).
        /// </summary>
        private void CommitByRefResults(MethodInfo m, object[] originalParas, object[] realparas)
        {
            foreach (ParameterInfo p in m.GetParameters().Where(p => p.ParameterType.IsByRef))
            {
                string key = Convert.ToString(originalParas[p.Position]);
                if (TryParseGuid(key, out Guid guid) && _instances.ContainsKey(guid))
                    _instances[guid] = realparas[p.Position];
            }
        }

        private string PackResult(object res, bool asobject)
        {
            string retval;
            bool msgpackable = true;
            try
            {
                retval = new ResultValue { value = res, error = false }.Msgpack;
            }
            catch (Exception)
            {
                msgpackable = false;
                retval = null;
            }

            if (!msgpackable || asobject)
            {
                Guid uuid = Guid.NewGuid();
                _instances[uuid] = res;
                retval = new ResultValue { error = false, value = uuid.ToString("X").ToUpper() }.Msgpack;
            }
            return retval;
        }

        private static string ErrorMsgpack(Exception ex)
        {
            if (ex is TargetInvocationException tie && tie.InnerException != null)
                return new ResultValue($"{tie.InnerException.Message}\n{tie.InnerException.StackTrace}").Msgpack;
            return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
        }

        private static bool IsNumeric(object o)
        {
            return o is sbyte || o is byte || o is short || o is ushort
                || o is int || o is uint || o is long || o is ulong
                || o is float || o is double;
        }

        private static bool IsNumericType(Type t)
        {
            return t == typeof(sbyte) || t == typeof(byte) || t == typeof(short) || t == typeof(ushort)
                || t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(ulong)
                || t == typeof(float) || t == typeof(double);
        }
    }
}

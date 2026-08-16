using System;
using MessagePack;

namespace Preon
{
    /// <summary>
    /// The uniform result envelope returned to JavaScript for every bridge call:
    /// <c>{ error: bool, value: any }</c>, serialized with MessagePack and
    /// base64-encoded for transport over WebUI's string-only channel.
    /// </summary>
    public class ResultValue
    {
        public bool error;
        public object value;

        public ResultValue()
        {
            error = false;
            value = "";
        }

        public ResultValue(object errmsg)
        {
            error = true;
            value = errmsg;
        }

        /// <summary>
        /// Base64-encoded MessagePack. Throws if <see cref="value"/> cannot be
        /// serialized — callers catch that to decide whether to fall back to the
        /// "store the object and return its id" (asobject) path.
        /// </summary>
        public string Msgpack
        {
            get
            {
                return Convert.ToBase64String(
                    MessagePackSerializer.Serialize(this, MessagePack.Resolvers.ContractlessStandardResolver.Options));
            }
        }
    }
}

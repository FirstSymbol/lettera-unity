using UnityEditor;
using UnityEngine;

namespace FirstSymbol.Lettera.Editor
{
    /// <summary>Object ids across Unity versions: an EntityId is never narrowed to an int; the CLI prints its raw number.</summary>
    internal static class EntityIds
    {
        /// <summary>The number the CLI prints for <paramref name="o"/> ("#" + number).</summary>
        public static ulong Raw(Object o)
        {
#if UNITY_6000_4_OR_NEWER
            return EntityId.ToULong(o.GetEntityId());
#else
            return (ulong)(int)o.GetEntityId();
#endif
        }

        /// <summary>The object a CLI number names, or null.</summary>
        public static Object Find(ulong raw)
        {
#if UNITY_6000_4_OR_NEWER
            return EditorUtility.EntityIdToObject(EntityId.FromULong(raw));
#else
            return EditorUtility.EntityIdToObject((EntityId)(int)raw);
#endif
        }

        /// <summary>The object a serialized reference points at, as an id.</summary>
        public static EntityId Reference(SerializedProperty property)
        {
#if UNITY_6000_4_OR_NEWER
            return property.objectReferenceEntityIdValue;
#else
            return (EntityId)property.objectReferenceInstanceIDValue;
#endif
        }

        public static void SetReference(SerializedProperty property, EntityId id)
        {
#if UNITY_6000_4_OR_NEWER
            property.objectReferenceEntityIdValue = id;
#else
            property.objectReferenceInstanceIDValue = (int)id;
#endif
        }
    }
}

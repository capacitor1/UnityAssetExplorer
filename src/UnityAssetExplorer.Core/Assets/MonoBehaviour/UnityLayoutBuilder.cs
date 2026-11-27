using System.Reflection;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.TypeTree;

// Unity marks [Serializable] and [NonSerialized] with metadata flags. The BCL properties that
// expose those flags are marked obsolete for formatter-based serialization, which is not what
// they are used for here: this is read-only layout inspection.
#pragma warning disable SYSLIB0050

namespace UnityAssetExplorer.Core.Assets.MonoBehaviour;

/// <summary>
/// Reconstructs the serialized layout Unity would write for a managed script type. The rules come
/// from Unity's own serialization logic: base classes first, then declared fields, skipping static,
/// const, readonly, [NonSerialized], and non-public fields without [SerializeField].
/// Anything this builder cannot represent exactly is rejected: a guessed layout would silently
/// decode the wrong bytes.
/// </summary>
internal sealed class UnityLayoutBuilder
{
    private const int Align = 0x4000;

    private readonly UnityVersion _version;
    private readonly uint _fileVersion;
    private readonly int _targetPlatform;
    private readonly CancellationToken _cancellationToken;
    private readonly HashSet<Type> _activeTypes = [];
    private readonly List<TypeTreeNode> _nodes = [];
    private readonly Stack<BuildWork> _work = [];

    internal UnityLayoutBuilder(UnityVersion version, uint fileVersion, int targetPlatform = 19,
        CancellationToken cancellationToken = default)
    {
        _version = version;
        _fileVersion = fileVersion;
        _targetPlatform = targetPlatform;
        _cancellationToken = cancellationToken;
    }

    internal TypeTree Build(Type scriptType)
    {
        Add("MonoBehaviour", "Base", 0, align: false);
        if (_targetPlatform == -2)
        {
            Add("UInt32", "m_ObjectHideFlags", 1, false);
            AddPptr("Object", "m_PrefabParentObject", 1);
            AddPptr("Object", "m_PrefabInternal", 1);
        }
        AddPptr("GameObject", "m_GameObject", 1);
        Add("UInt8", "m_Enabled", 1, align: true);
        AddPptr("MonoScript", "m_Script", 1);
        AddString("m_Name", 1);
        _work.Push(new(WorkKind.EnterClass, scriptType, string.Empty, 1, false, scriptType.FullName ?? scriptType.Name));
        while (_work.TryPop(out var work))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (work.Kind == WorkKind.ExitClass) _activeTypes.Remove(work.Type);
            else if (work.Kind == WorkKind.EnterClass) AddClassFields(work);
            else AddField(work.Type, work.Name, work.Level, work.IsElement, work.Path);
        }

        return new TypeTree { Nodes = _nodes, StringBuffer = [] };
    }

    /// <summary>Adds serializable fields from the whole base chain, base classes first.</summary>
    private void AddClassFields(BuildWork work)
    {
        var type = work.Type;
        // A serializable class that contains itself would recurse forever. This is a real cycle,
        // not a size policy: the layout cannot be represented at all.
        if (!_activeTypes.Add(type))
        {
            throw new NotSupportedException(
                $"Field '{work.Path}' contains recursive serializable type '{type.FullName}'; its inline layout would be infinite.");
        }

        _work.Push(work with { Kind = WorkKind.ExitClass });
        var chain = new Stack<Type>();
        for (var current = type; current is not null && !IsSerializationRoot(current); current = current.BaseType)
        {
            chain.Push(current);
        }

        var fields = new List<BuildWork>();
        foreach (var current in chain)
        {
            foreach (var field in current.GetFields(BindingFlags.Instance | BindingFlags.Public |
                                                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var path = work.Path + "." + field.Name;
                if (!ShouldSerialize(field, path)) continue;
                // A derived field with the same name hides the base one in Unity.
                if (!ReferenceEquals(current, type) && IsHiddenByDerived(type, current, field.Name)) continue;
                fields.Add(new(WorkKind.Field, field.FieldType, field.Name, work.Level, false, path));
            }
        }
        for (var i = fields.Count - 1; i >= 0; i--) _work.Push(fields[i]);
    }

    private static bool IsHiddenByDerived(Type scriptType, Type declaring, string name)
    {
        for (var current = scriptType; current is not null && !ReferenceEquals(current, declaring);
             current = current.BaseType)
        {
            if (current.GetField(name, BindingFlags.Instance | BindingFlags.Public |
                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSerializationRoot(Type type)
        => type.FullName is "System.Object" or "System.ValueType" or "UnityEngine.MonoBehaviour" or
            "UnityEngine.ScriptableObject" or "UnityEngine.Behaviour" or "UnityEngine.Component" or
            "UnityEngine.Object";

    private static bool ShouldSerialize(FieldInfo field, string path)
    {
        if (field.IsStatic || field.IsLiteral || field.IsInitOnly || field.IsNotSerialized)
        {
            return false;
        }

        foreach (var attribute in field.CustomAttributes)
        {
            if (HasAttribute(attribute, "NonSerializedAttribute", "System.NonSerializedAttribute"))
            {
                return false;
            }

            if (HasAttribute(attribute, "SerializeReference", "UnityEngine.SerializeReference"))
            {
                throw new NotSupportedException(
                    $"Field '{path}' uses [SerializeReference]; managed-reference encoding cannot be reconstructed from an inline field layout.");
            }
        }

        if (field.IsPublic)
        {
            return true;
        }

        foreach (var attribute in field.CustomAttributes)
        {
            if (HasAttribute(attribute, "SerializeField", "UnityEngine.SerializeField"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Attribute identity must not depend on the attribute type resolving: MetadataLoadContext
    /// can expose attributes whose type lives in an assembly that is not part of the resolver.
    /// </summary>
    private static bool HasAttribute(CustomAttributeData attribute, string shortName, string fullName)
    {
        try
        {
            var type = attribute.AttributeType;
            return type.FullName == fullName || type.FullName == fullName + "Attribute";
        }
        catch (Exception ex) when (ex is FileNotFoundException or TypeLoadException or BadImageFormatException)
        {
            var name = attribute.Constructor.DeclaringType?.FullName;
            return name == fullName || name == fullName + "Attribute";
        }
    }

    private void AddField(Type type, string name, int level, bool isElement, string path)
    {
        var fullName = type.FullName ?? type.Name;
        if (TryAddPrimitive(fullName, name, level, isElement))
        {
            return;
        }

        if (fullName == "System.String")
        {
            AddString(name, level);
            return;
        }

        if (type.IsEnum)
        {
            Add("SInt32", name, level, align: false);
            return;
        }

        if (type.IsArray && type.GetArrayRank() == 1 && type.GetElementType() is { } element)
        {
            AddArray(element, name, level, path);
            return;
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition().FullName;
            if (definition == "System.Collections.Generic.List`1")
            {
                AddArray(type.GetGenericArguments()[0], name, level, path);
                return;
            }

            // Known BCL containers are not serialized by Unity. A private serializable container
            // is different: refusing it explicitly is safer than silently dropping its bytes.
            if (definition?.StartsWith("System.", StringComparison.Ordinal) != true && IsSerializableType(type))
                throw new NotSupportedException($"Field '{path}' uses unsupported private generic container '{fullName}'.");
            return;
        }

        if (IsUnityObject(type))
        {
            AddPptr(type.Name, name, level);
            return;
        }

        if (TryAddUnityStruct(fullName, name, level))
        {
            return;
        }

        if (!IsSerializableType(type))
        {
            // Unity skips fields whose type it does not serialize (Coroutine, delegates, object,
            // interfaces, ...). That is different from a serializable type we cannot model.
            return;
        }

        Add(type.Name, name, level, align: true);
        _work.Push(new(WorkKind.EnterClass, type, name, checked(level + 1), isElement, path));
    }

    private bool TryAddPrimitive(string fullName, string name, int level, bool isElement)
    {
        var type = fullName switch
        {
            "System.Boolean" => "bool",
            "System.Byte" => "UInt8",
            "System.SByte" => "SInt8",
            "System.Char" => "char",
            "System.Int16" => "SInt16",
            "System.UInt16" => "UInt16",
            "System.Int32" => "SInt32",
            "System.UInt32" => "UInt32",
            "System.Int64" => "SInt64",
            "System.UInt64" => "UInt64",
            "System.Single" => "float",
            "System.Double" => "double",
            _ => null,
        };
        if (type is null)
        {
            return false;
        }

        var needsAlign = type is not ("SInt32" or "UInt32" or "float" or "SInt64" or "UInt64" or "double");
        Add(type, name, level, align: needsAlign && !isElement);
        return true;
    }

    private bool TryAddUnityStruct(string fullName, string name, int level)
    {
        switch (fullName)
        {
            case "UnityEngine.Vector2":
                Add("Vector2f", name, level, true);
                Float("x", level + 1); Float("y", level + 1);
                return true;
            case "UnityEngine.Vector2Int":
                Add("Vector2Int", name, level, true);
                Add("SInt32", "x", level + 1, false); Add("SInt32", "y", level + 1, false);
                return true;
            case "UnityEngine.Vector3":
                Add("Vector3f", name, level, true);
                Float("x", level + 1); Float("y", level + 1); Float("z", level + 1);
                return true;
            case "UnityEngine.Vector3Int":
                Add("Vector3Int", name, level, true);
                Add("SInt32", "x", level + 1, false); Add("SInt32", "y", level + 1, false);
                Add("SInt32", "z", level + 1, false);
                return true;
            case "UnityEngine.Vector4":
                Add("Vector4f", name, level, true);
                Float("x", level + 1); Float("y", level + 1); Float("z", level + 1); Float("w", level + 1);
                return true;
            case "UnityEngine.Quaternion":
                Add("Quaternionf", name, level, true);
                Float("x", level + 1); Float("y", level + 1); Float("z", level + 1); Float("w", level + 1);
                return true;
            case "UnityEngine.Color":
                Add("ColorRGBA", name, level, true);
                Float("r", level + 1); Float("g", level + 1); Float("b", level + 1); Float("a", level + 1);
                return true;
            case "UnityEngine.Color32":
                Add("ColorRGBA", name, level, true);
                Add("UInt32", "rgba", level + 1, false);
                return true;
            case "UnityEngine.Rect":
                Add("Rectf", name, level, true);
                Float("x", level + 1); Float("y", level + 1); Float("width", level + 1); Float("height", level + 1);
                return true;
            case "UnityEngine.RectInt":
                Add("RectInt", name, level, true);
                Add("SInt32", "x", level + 1, false); Add("SInt32", "y", level + 1, false);
                Add("SInt32", "width", level + 1, false); Add("SInt32", "height", level + 1, false);
                return true;
            case "UnityEngine.Bounds":
                Add("Bounds", name, level, true);
                AddVec3("m_Center", level + 1); AddVec3("m_Extent", level + 1);
                return true;
            case "UnityEngine.BoundsInt":
                Add("BoundsInt", name, level, true);
                AddInt3("m_Position", level + 1); AddInt3("m_Size", level + 1);
                return true;
            case "UnityEngine.Matrix4x4":
                Add("Matrix4x4f", name, level, true);
                for (var row = 0; row < 4; row++)
                {
                    for (var column = 0; column < 4; column++)
                    {
                        Float($"e{row}{column}", level + 1);
                    }
                }
                return true;
            case "UnityEngine.LayerMask":
                Add("SInt32", name, level, false);
                return true;
            case "UnityEngine.AnimationCurve":
                AddAnimationCurve(name, level);
                return true;
            case "UnityEngine.Gradient":
                AddGradient(name, level);
                return true;
            case "UnityEngine.RectOffset":
                Add("RectOffset", name, level, false);
                Add("SInt32", "m_Left", level + 1, false); Add("SInt32", "m_Right", level + 1, false);
                Add("SInt32", "m_Top", level + 1, false); Add("SInt32", "m_Bottom", level + 1, false);
                return true;
            case "UnityEngine.PropertyName":
                Add("PropertyName", name, level, false);
                AddString("id", level + 1);
                return true;
            default:
                return false;
        }
    }

    private void AddAnimationCurve(string name, int level)
    {
        Add("AnimationCurve", name, level, false);
        Add("vector", "m_Curve", level + 1, false);
        Add("Array", "Array", level + 2, true);
        Add("SInt32", "size", level + 3, false);
        Add("Keyframe", "data", level + 3, false);
        Float("time", level + 4); Float("value", level + 4);
        Float("inSlope", level + 4); Float("outSlope", level + 4);
        if (_version.AtLeast(2018))
        {
            Add("SInt32", "weightedMode", level + 4, false);
            Float("inWeight", level + 4); Float("outWeight", level + 4);
        }

        Add("SInt32", "m_PreInfinity", level + 1, false);
        Add("SInt32", "m_PostInfinity", level + 1, false);
        if (_version.AtLeast(5, 3))
        {
            Add("SInt32", "m_RotationOrder", level + 1, false);
        }
    }

    private void AddGradient(string name, int level)
    {
        Add("Gradient", name, level, false);
        for (var i = 0; i < 8; i++)
        {
            if (_version.AtLeast(5, 6))
            {
                Add("ColorRGBA", $"key{i}", level + 1, false);
                Float("r", level + 2); Float("g", level + 2); Float("b", level + 2); Float("a", level + 2);
            }
            else
            {
                Add("ColorRGBA", $"key{i}", level + 1, false);
                Add("UInt32", "rgba", level + 2, false);
            }

            Add("UInt16", $"ctime{i}", level + 1, false);
            Add("UInt16", $"atime{i}", level + 1, false);
        }

        if (_version.AtLeast(5, 5))
        {
            Add("SInt32", "m_Mode", level + 1, false);
        }

        Add("UInt8", "m_NumColorKeys", level + 1, false);
        Add("UInt8", "m_NumAlphaKeys", level + 1, false);
    }

    private void AddArray(Type element, string name, int level, string path)
    {
        if (element.IsArray || element.FullName == "System.Object" || element.IsInterface ||
            (!IsSerializableType(element) && !IsUnityObject(element))) return;
        Add("vector", name, level, false);
        Add("Array", "Array", level + 1, true);
        Add("SInt32", "size", level + 2, false);
        _work.Push(new(WorkKind.Field, element, "data", checked(level + 2), true, path + "[]"));
    }

    private void AddString(string name, int level)
    {
        Add("string", name, level, false);
        Add("Array", "Array", level + 1, false);
        Add("SInt32", "size", level + 2, false);
        Add("char", "data", level + 2, false);
    }

    private void AddPptr(string typeName, string name, int level)
    {
        Add($"PPtr<{typeName}>", name, level, false);
        Add("SInt32", "m_FileID", level + 1, false);
        Add(_fileVersion >= 14 ? "SInt64" : "SInt32", "m_PathID", level + 1, false);
    }

    private void AddVec3(string name, int level)
    {
        Add("Vector3f", name, level, false);
        Float("x", level + 1); Float("y", level + 1); Float("z", level + 1);
    }

    private void AddInt3(string name, int level)
    {
        Add("Vector3Int", name, level, false);
        Add("SInt32", "x", level + 1, false);
        Add("SInt32", "y", level + 1, false);
        Add("SInt32", "z", level + 1, false);
    }

    private void Float(string name, int level) => Add("float", name, level, false);

    private void Add(string type, string name, int level, bool align)
    {
        _nodes.Add(new TypeTreeNode
        {
            Type = type,
            Name = name,
            Level = level,
            MetaFlag = align ? Align : 0,
            ByteSize = type switch
            {
                "bool" or "UInt8" or "SInt8" => 1,
                "char" or "SInt16" or "UInt16" => 2,
                "SInt32" or "UInt32" or "float" => 4,
                "SInt64" or "UInt64" or "double" => 8,
                _ => -1,
            },
        });
    }

    private static bool IsUnityObject(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.FullName == "UnityEngine.Object")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSerializableType(Type type)
    {
        if (type.IsInterface || type.IsPointer || type.IsByRef ||
            type.FullName is "System.Object" or "System.ValueType" or "UnityEngine.Coroutine") return false;
        for (var current = type; current is not null; current = current.BaseType)
            if (current.FullName == "System.MulticastDelegate") return false;
        if (type.IsPrimitive || type.IsEnum)
        {
            return true;
        }

        // [Serializable] is a type flag in metadata, not a custom attribute.
        if (type.IsSerializable)
        {
            return true;
        }

        foreach (var attribute in type.CustomAttributes)
        {
            if (HasAttribute(attribute, "SerializableAttribute", "System.SerializableAttribute"))
            {
                return true;
            }
        }

        return false;
    }

    private enum WorkKind { EnterClass, Field, ExitClass }
    private readonly record struct BuildWork(WorkKind Kind, Type Type, string Name, int Level, bool IsElement, string Path);
}

using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Xml;

namespace WorldMLSchemaGen;

/// <summary>
/// Generates Docs/worldml.xsd from the live V12 assemblies. It reflects every
/// public, non-abstract ComponentBase subclass and writes the WorldML grammar
/// plus one complex type per component, so the schema cannot drift from the
/// engine without a regeneration.
/// </summary>
internal static class Program
{
    private const string Xs = "http://www.w3.org/2001/XMLSchema";
    private const string Vc = "http://www.w3.org/2007/XMLSchema-versioning";

    /// <summary>Members that are never worth authoring. The schema otherwise
    /// follows the parser rather than the serializer: the parser accepts any
    /// writable property, including [BsonIgnore] input aliases such as
    /// MeshRendererComponent.Mesh, and matches names case-insensitively.</summary>
    private static readonly HashSet<string> NeverAuthor = new(StringComparer.Ordinal)
    {
        "Id", "EntityId", "Owner", "IsDirty", "Name", "Uid"
    };

    private static readonly string[] DefaultProbes =
    [
        "V12-Engine/bin/Release/net10.0",
        "V12.Rendering/bin/Release/net10.0",
        "V12.Audio/bin/Release/net10.0",
        "V12.Audio.OwnAudio/bin/Release/net10.0",
        "V12.Basic/bin/Release/net10.0",
        "V12.Physics/bin/Release/net10.0",
        "V12.Vehicle/bin/Release/net10.0",
        "V12.Gravity/bin/Release/net10.0",
        "V12.Skeletal/bin/Release/net10.0",
        "V12.Voxel/bin/Release/net10.0",
        "V12.Paper/bin/Release/net10.0",
        "V12.Runtime/bin/Release/net10.0",
        "V12.Editor/bin/Release/net10.0",
        "V12.Pak/bin/Release/net10.0"
    ];

    /// <summary>Global element names the schema already owns. A component with
    /// one of these class names cannot also be a terse tag.</summary>
    private static readonly HashSet<string> ReservedElementNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "World", "Element", "LocalTransform", "Templates", "Template", "Instance",
        "Component", "Transform", "TransformComponent"
    };

    private static int Main(string[] args)
    {
        string outPath = "Docs/worldml.xsd";
        var probes = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out":
                    outPath = args[++i];
                    break;
                case "--probe":
                    probes.Add(args[++i]);
                    break;
                case "--help":
                case "-h":
                    Console.WriteLine("Usage: WorldMLSchemaGen [--out <path>] [--probe <dir>]...");
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    return 2;
            }
        }

        if (probes.Count == 0)
            probes.AddRange(DefaultProbes);

        var probeDirs = probes
            .Select(Path.GetFullPath)
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (probeDirs.Count == 0)
        {
            Console.Error.WriteLine("No probe directories exist. Build the engine first, or pass --probe.");
            return 1;
        }

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (var dir in probeDirs)
            {
                var candidate = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(candidate))
                    return context.LoadFromAssemblyPath(candidate);
            }
            return null;
        };

        var assemblies = LoadAssemblies(probeDirs);
        var v12 = assemblies.FirstOrDefault(a => a.GetName().Name == "V12")
                  ?? throw new InvalidOperationException("V12.dll was not found in the probe directories.");

        var componentBase = v12.GetType("V12.Components.ComponentBase", throwOnError: true)!;
        var iComponent = v12.GetType("V12.Core.Core.Interfaces.IComponent", throwOnError: true)!;

        var types = new List<Type>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var assembly in assemblies)
        {
            foreach (var type in SafeGetTypes(assembly))
            {
                if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition) continue;
                if (!componentBase.IsAssignableFrom(type)) continue;
                if (!(type.IsPublic || type.IsNestedPublic)) continue;
                if (!seen.Add(type.FullName ?? type.Name)) continue;
                types.Add(type);
            }
        }

        types.Sort(static (a, b) => string.CompareOrdinal(a.FullName, b.FullName));

        var models = types.Select(t => BuildModel(t, iComponent)).ToList();
        var simpleCounts = models
            .GroupBy(m => m.SimpleName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        foreach (var model in models)
            model.SimpleNameIsUnique = simpleCounts[model.SimpleName] == 1;

        GenerateSchema(outPath, models, probeDirs, assemblies.Count);

        Console.WriteLine($"Wrote {outPath} with {models.Count} component types.");
        return 0;
    }

    private static List<Assembly> LoadAssemblies(IReadOnlyList<string> probeDirs)
    {
        var loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        // V12 first: everything else resolves against it.
        foreach (var dir in probeDirs)
        {
            var v12Path = Path.Combine(dir, "V12.dll");
            if (!File.Exists(v12Path)) continue;
            loaded["V12"] = AssemblyLoadContext.Default.LoadFromAssemblyPath(v12Path);
            break;
        }

        foreach (var dir in probeDirs)
        {
            foreach (var path in Directory.EnumerateFiles(dir, "V12*.dll"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (loaded.ContainsKey(name)) continue;
                try
                {
                    loaded[name] = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Skipped {name}: {ex.Message}");
                }
            }
        }

        return loaded.Values.ToList();
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not enumerate {assembly.GetName().Name}: {ex.Message}");
            return [];
        }
    }

    private static ComponentModel BuildModel(Type type, Type iComponent)
    {
        var attrs = new List<AttrDecl>();
        var names = new HashSet<string>(StringComparer.Ordinal);

        void AddCore(string name, string xsdType, string? doc)
        {
            if (!names.Add(name)) return;
            attrs.Add(new AttrDecl(name, xsdType, doc));
        }

        // The writer emits PascalCase; older worlds and templates use camelCase.
        // The parser matches case-insensitively, so both spellings are legal.
        void Add(string name, string xsdType, string? doc)
        {
            AddCore(name, xsdType, doc);
            if (name.Length > 0 && char.IsUpper(name[0]))
                AddCore(char.ToLowerInvariant(name[0]) + name[1..], xsdType, $"camelCase alias of {name}.");
        }

        // Component identity is written as lowercase attributes.
        AddCore("type", "xs:string", "Canonical type name when the node is <Component>. Simple or fully qualified class name.");
        AddCore("typename", "xs:string", "Alias for type=.");
        AddCore("name", "xs:string", "Component name used by component references and #name selectors.");
        AddCore("uid", "xs:string", "Optional pinned GUID (32 hex characters). Survives renames.");

        PropertyInfo[] properties;
        try
        {
            properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Skipped properties of {type.FullName}: {ex.Message}");
            properties = [];
        }

        foreach (var prop in properties)
        {
            try
            {
                if (!prop.CanWrite || prop.GetIndexParameters().Length != 0) continue;
                if (NeverAuthor.Contains(prop.Name)) continue;

                var pt = prop.PropertyType;
                if (IsSyncValue(pt, iComponent)) continue;

                if (IsReference(pt))
                {
                    Add(prop.Name, "selectorValue", $"Reference selector for {prop.Name}.");
                    Add(prop.Name + "Hint", "xs:string", "Advisory fingerprint used only to rank relink suggestions.");
                    continue;
                }

                if (TryGetListElementType(pt, out var elementType))
                {
                    if (elementType == typeof(string))
                        Add(prop.Name, "xs:string", "List<string>. Separate items with ',' or ';'.");
                    // Object lists are authored as child blocks, not attributes.
                    continue;
                }

                if (pt != typeof(string) && (pt.IsInterface || iComponent.IsAssignableFrom(pt)))
                {
                    Add(prop.Name, "xs:string", "Component name, resolved after the element is built.");
                    continue;
                }

                if (IsSimple(pt))
                {
                    Add(prop.Name, XsdTypeFor(pt), DescribeSimple(pt));
                }
                // Complex representable values are authored as <Prop><Value .../></Prop>.
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  skipped {type.Name}.{prop.Name}: {ex.Message}");
            }
        }

        FieldInfo[] fields;
        try
        {
            fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
        }
        catch
        {
            fields = [];
        }

        foreach (var field in fields)
        {
            try
            {
                if (field.IsInitOnly || field.IsLiteral) continue;
                if (!IsSimple(field.FieldType)) continue;
                if (NeverAuthor.Contains(field.Name)) continue;
                Add(field.Name, XsdTypeFor(field.FieldType),
                    "Public field (parser accepts scalar fields as a fallback).");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  skipped field {type.Name}.{field.Name}: {ex.Message}");
            }
        }

        var (category, display) = ReadComponentEntry(type);
        var aliases = ReadAliases(type);

        var doc = new StringBuilder();
        doc.Append(type.Name);
        doc.Append(" - ");
        doc.Append(type.FullName);
        if (!string.IsNullOrEmpty(category) || !string.IsNullOrEmpty(display))
        {
            doc.Append(". Catalogue: ");
            doc.Append(string.IsNullOrEmpty(category) ? "?" : category);
            if (!string.IsNullOrEmpty(display))
            {
                doc.Append(" / ");
                doc.Append(display);
            }
        }
        if (aliases.Count > 0)
        {
            doc.Append(". Aliases: ");
            doc.Append(string.Join(", ", aliases));
        }
        doc.Append('.');

        return new ComponentModel
        {
            FullName = type.FullName ?? type.Name,
            SimpleName = type.Name,
            SchemaTypeName = SchemaTypeName(type),
            SimpleNameIsUnique = true,
            Attributes = attrs,
            Aliases = aliases,
            Documentation = doc.ToString()
        };
    }

    private static string SchemaTypeName(Type type)
    {
        var full = type.FullName ?? type.Name;
        var sb = new StringBuilder("component_");
        foreach (var ch in full)
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        sb.Append("_type");
        return sb.ToString();
    }

    private static bool IsReference(Type t)
        => t.FullName is "V12.Core.References.ElementRef" or "V12.Core.References.ComponentRef";

    private static bool IsSyncValue(Type t, Type iComponent)
    {
        try
        {
            var syncValue = iComponent.Assembly.GetType("V12.Core.Networking.ISyncValue");
            return syncValue is not null && syncValue.IsAssignableFrom(t);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetListElementType(Type type, out Type elementType)
    {
        elementType = typeof(void);
        if (!type.IsGenericType) return false;
        if (type.GetGenericTypeDefinition() != typeof(List<>)) return false;
        elementType = type.GetGenericArguments()[0];
        return true;
    }

    private static bool IsSimple(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsEnum
            || t == typeof(string)
            || t == typeof(bool)
            || t == typeof(float)
            || t == typeof(double)
            || t == typeof(decimal)
            || t == typeof(byte)
            || t == typeof(sbyte)
            || t == typeof(short)
            || t == typeof(ushort)
            || t == typeof(int)
            || t == typeof(uint)
            || t == typeof(long)
            || t == typeof(ulong)
            || t == typeof(char);
    }

    private static string XsdTypeFor(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(bool)) return "boolValue";
        if (t == typeof(float) || t == typeof(double) || t == typeof(decimal)) return "numberValue";
        if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort)
            || t == typeof(int) || t == typeof(long) || t == typeof(ulong)) return "intValue";
        if (t == typeof(uint)) return "uintValue";
        return "xs:string";
    }

    private static string? DescribeSimple(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t.IsEnum)
        {
            try
            {
                return "Enum (case-insensitive): " + string.Join(", ", Enum.GetNames(t)) + ".";
            }
            catch
            {
                return "Enum value (case-insensitive).";
            }
        }
        return null;
    }

    private static (string? Category, string? Display) ReadComponentEntry(Type type)
    {
        try
        {
            foreach (var cad in type.GetCustomAttributesData())
            {
                if (cad.AttributeType.Name != "ComponentEntryAttribute") continue;
                string? category = cad.ConstructorArguments.Count > 0 ? cad.ConstructorArguments[0].Value as string : null;
                string? display = cad.ConstructorArguments.Count > 1 ? cad.ConstructorArguments[1].Value as string : null;
                return (category, display);
            }
        }
        catch
        {
        }
        return (null, null);
    }

    private static List<string> ReadAliases(Type type)
    {
        var aliases = new List<string>();
        try
        {
            foreach (var cad in type.GetCustomAttributesData())
            {
                if (cad.AttributeType.Name != "ComponentAliasAttribute") continue;
                if (cad.ConstructorArguments.Count == 0) continue;
                if (cad.ConstructorArguments[0].Value is string name && !string.IsNullOrWhiteSpace(name))
                    aliases.Add(name);
            }
        }
        catch
        {
        }
        return aliases;
    }

    private static void GenerateSchema(
        string outPath,
        IReadOnlyList<ComponentModel> models,
        IReadOnlyList<string> probeDirs,
        int assemblyCount)
    {
        var fullOut = Path.GetFullPath(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace
        };

        using var stream = File.Create(fullOut);
        using var w = XmlWriter.Create(stream, settings);
        w.WriteStartDocument();
        w.WriteComment(
            " WorldML schema (XSD 1.1). " +
            $"Generated by tools/WorldMLSchemaGen from {assemblyCount} V12 assemblies and {models.Count} component types. " +
            "Regenerate after adding or changing a ComponentBase subclass by running the WorldMLSchemaGen project. " +
            "XSD 1.1 is required for the per-component type= alternatives. ");

        w.WriteStartElement("xs", "schema", Xs);
        w.WriteAttributeString("version", "1.1");
        w.WriteAttributeString("vc", "minVersion", Vc, "1.1");
        w.WriteAttributeString("elementFormDefault", "unqualified");
        w.WriteAttributeString("attributeFormDefault", "unqualified");

        WriteDocumentation(w,
            "WorldML: the V12 scene XML format. Elements own their pose in a " +
            "<LocalTransform> block and attach <Component type=\"...\"> children. " +
            "Known component types validate their attributes; unknown types and " +
            "component child blocks pass through so newer assemblies keep loading. " +
            "Probe directories: " +
            string.Join(", ", probeDirs.Select(p =>
                Path.GetRelativePath(Directory.GetCurrentDirectory(), p).Replace('\\', '/'))));

        WriteScalarTypes(w);
        foreach (var model in models)
            WriteComponentType(w, model);
        WriteRootTypes(w, models);

        w.WriteEndElement(); // xs:schema
        w.WriteEndDocument();
        w.Flush();
    }

    private static void WriteScalarTypes(XmlWriter w)
    {
        SimplePattern(w, "boolLiteral",
            "[Tt][Rr][Uu][Ee]|[Ff][Aa][Ll][Ss][Ee]|1|0",
            "WorldML boolean: True/False (any case), or 1/0.");

        SimplePattern(w, "interpolation",
            @"\$\{[A-Za-z0-9_]+\}",
            "A ${key} template placeholder. The parser replaces it before reading the value.");

        const string number = @"[-+]?([0-9]+(\.[0-9]*)?|\.[0-9]+)([eE][-+]?[0-9]+)?";

        SimplePattern(w, "numberLiteral", number,
            "Invariant-culture number, for example -0.5 or 4.2e3.");

        SimplePattern(w, "intLiteral", @"[-+]?[0-9]+",
            "Invariant-culture integer.");

        SimplePattern(w, "uintLiteral", @"[+]?[0-9]+",
            "Non-negative integer.");

        SimpleUnion(w, "boolValue", "boolLiteral interpolation",
            "A boolean literal or a template placeholder.");

        SimpleUnion(w, "numberValue", "numberLiteral interpolation",
            "A number or a template placeholder.");

        SimpleUnion(w, "intValue", "intLiteral interpolation",
            "An integer or a template placeholder.");

        SimpleUnion(w, "uintValue", "uintLiteral interpolation",
            "A non-negative integer or a template placeholder.");

        SimplePattern(w, "uidLiteral",
            @"[0-9a-fA-F]{32}|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
            "A pinned GUID: 32 hex characters as written by the serializer, or the hyphenated form.");

        SimplePattern(w, "selectorValue", @".+",
            "A reference selector: an element name, a path, @uid, or name#component.");

        // Vector text accepts three numbers or ${key} placeholders. A value can
        // be "(x, y, z)", "[x; y; z]" or whitespace separated.
        string val = $@"({number}|\$\{{[A-Za-z0-9_]+\}})";
        SimplePattern(w, "vector3Literal",
            $@"\s*[\(\[]?\s*{val}\s*[,;\s]\s*{val}\s*[,;\s]\s*{val}\s*[\)\]]?\s*",
            "Three numbers (or template placeholders) separated by ',', ';' or whitespace.");

        SimplePattern(w, "rotationLiteral",
            $@"\s*[\(\[]?\s*{val}\s*[,;\s]\s*{val}\s*[,;\s]\s*{val}(\s*[,;\s]\s*{val})?\s*[\)\]]?\s*",
            "Rotation in XYZ Euler degrees (pitch, yaw, roll), or a legacy four-value quaternion x,y,z,w.");
    }

    private static void WriteComponentType(XmlWriter w, ComponentModel model)
    {
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteAttributeString("name", model.SchemaTypeName);
        WriteDocumentation(w, model.Documentation);

        w.WriteStartElement("xs", "sequence", Xs);
        w.WriteStartElement("xs", "any", Xs);
        w.WriteAttributeString("namespace", "##any");
        w.WriteAttributeString("processContents", "skip");
        w.WriteAttributeString("minOccurs", "0");
        w.WriteAttributeString("maxOccurs", "unbounded");
        WriteDocumentation(w,
            "Complex value blocks (<Prop><Value .../></Prop>), list blocks " +
            "(<Items><Item .../></Items>) and component payloads (SVG, mesh " +
            "vertices) are skipped on purpose: WorldML accepts any child block " +
            "name, so only the attributes are validated.");
        w.WriteEndElement(); // xs:any
        w.WriteEndElement(); // xs:sequence

        foreach (var attr in model.Attributes)
            WriteAttribute(w, attr);

        w.WriteEndElement(); // xs:complexType
    }

    private static void WriteRootTypes(XmlWriter w, IReadOnlyList<ComponentModel> models)
    {
        // Element, reused by World/Template/Element.
        // Element content is shared by the strict and template shapes.
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteAttributeString("name", "ElementContentType");
        WriteDocumentation(w, "Children shared by every element: a pose block, components, instances and nested elements.");
        w.WriteStartElement("xs", "sequence", Xs);
        w.WriteStartElement("xs", "choice", Xs);
        w.WriteAttributeString("minOccurs", "0");
        w.WriteAttributeString("maxOccurs", "unbounded");
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "LocalTransform");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Transform");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "TransformComponent");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Instance");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Component");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Element");
        w.WriteEndElement();
        foreach (var model in models)
        {
            if (!IsTerseComponent(model)) continue;
            w.WriteStartElement("xs", "element", Xs);
            w.WriteAttributeString("ref", model.SimpleName);
            w.WriteEndElement();
        }
        w.WriteEndElement(); // xs:choice
        w.WriteEndElement(); // xs:sequence
        w.WriteEndElement(); // xs:complexType

        void WriteElementAttributes()
        {
            WriteAttribute(w, new AttrDecl("name", "xs:string", "Element name used by Find, bindings and reference selectors."));
            WriteAttribute(w, new AttrDecl("description", "xs:string", "Author-facing note."));
            WriteAttribute(w, new AttrDecl("uid", "uidLiteral", "Optional pinned GUID. The only identity that survives renames."));
            WriteAttribute(w, new AttrDecl("template", "xs:string", "Expands this template as the element's children."));
            WriteAttribute(w, new AttrDecl("type", "xs:string", "Legacy no-op on elements; the parser ignores it. Components use type= to pick their class."));
        }

        // Strict shape: no template, so an unknown attribute is a typo.
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteAttributeString("name", "ElementType");
        WriteDocumentation(w, "An ordinary element. Only name, description, uid and template are allowed.");
        w.WriteStartElement("xs", "complexContent", Xs);
        w.WriteStartElement("xs", "extension", Xs);
        w.WriteAttributeString("base", "ElementContentType");
        WriteElementAttributes();
        w.WriteEndElement(); // xs:extension
        w.WriteEndElement(); // xs:complexContent
        w.WriteEndElement(); // xs:complexType

        // Template shape: any extra attribute is a ${key} override.
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteAttributeString("name", "ElementOverridesType");
        WriteDocumentation(w, "An element with template=; any other attribute is a ${key} override.");
        w.WriteStartElement("xs", "complexContent", Xs);
        w.WriteStartElement("xs", "extension", Xs);
        w.WriteAttributeString("base", "ElementContentType");
        WriteElementAttributes();
        w.WriteStartElement("xs", "anyAttribute", Xs);
        w.WriteAttributeString("processContents", "lax");
        WriteDocumentation(w, "Template overrides: any other attribute is a ${key} replacement used only when template= is present.");
        w.WriteEndElement(); // xs:anyAttribute
        w.WriteEndElement(); // xs:extension
        w.WriteEndElement(); // xs:complexContent
        w.WriteEndElement(); // xs:complexType

        // The global element picks the shape from template=.
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("name", "Element");
        w.WriteAttributeString("type", "xs:anyType");
        WriteDocumentation(w, "The scene object. Owns a LocalTransform and attaches components.");
        w.WriteStartElement("xs", "alternative", Xs);
        w.WriteAttributeString("test", "@template != ''");
        w.WriteAttributeString("type", "ElementOverridesType");
        w.WriteEndElement();
        w.WriteStartElement("xs", "alternative", Xs);
        w.WriteAttributeString("type", "ElementType");
        w.WriteEndElement();
        w.WriteEndElement(); // xs:element Element

        // LocalTransform
        StartGlobalElement(w, "LocalTransform", "Element pose. Position and Scale default to (0,0,0) and (1,1,1).");
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteStartElement("xs", "all", Xs);
        WriteLocalLeaf(w, "Position", "vector3Literal", "Position x,y,z. Defaults to 0,0,0.");
        WriteLocalLeaf(w, "Rotation", "rotationLiteral", "Rotation as XYZ Euler degrees (pitch, yaw, roll). A four-value quaternion is still read.");
        WriteLocalLeaf(w, "Scale", "vector3Literal", "Scale x,y,z. Defaults to 1,1,1.");
        w.WriteEndElement(); // xs:all
        w.WriteEndElement(); // xs:complexType
        w.WriteEndElement(); // xs:element LocalTransform

        // Legacy <Transform> block: the parser skips it. Accept it so old files
        // still validate instead of being rejected for a node that is ignored.
        StartGlobalElement(w, "Transform", "Legacy transform block. Parsed as a value block and ignored; use LocalTransform.");
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteStartElement("xs", "sequence", Xs);
        w.WriteStartElement("xs", "any", Xs);
        w.WriteAttributeString("namespace", "##any");
        w.WriteAttributeString("processContents", "skip");
        w.WriteAttributeString("minOccurs", "0");
        w.WriteAttributeString("maxOccurs", "unbounded");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("xs", "anyAttribute", Xs);
        w.WriteAttributeString("processContents", "lax");
        w.WriteEndElement();
        w.WriteEndElement(); // xs:complexType
        w.WriteEndElement(); // xs:element Transform

        // Legacy <TransformComponent>: read as pose data and never attached.
        StartGlobalElement(w, "TransformComponent", "Legacy pose node, read as Position/Rotation and never attached.");
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteStartElement("xs", "sequence", Xs);
        w.WriteStartElement("xs", "any", Xs);
        w.WriteAttributeString("namespace", "##any");
        w.WriteAttributeString("processContents", "skip");
        w.WriteAttributeString("minOccurs", "0");
        w.WriteAttributeString("maxOccurs", "unbounded");
        w.WriteEndElement();
        w.WriteEndElement();
        foreach (var legacy in new[] { "x", "y", "z", "rotation", "rotationX", "rotationY", "rotationZ" })
            WriteAttribute(w, new AttrDecl(legacy, "numberValue", "Legacy transform channel."));
        w.WriteStartElement("xs", "anyAttribute", Xs);
        w.WriteAttributeString("processContents", "lax");
        w.WriteEndElement();
        w.WriteEndElement(); // xs:complexType
        w.WriteEndElement(); // xs:element TransformComponent

        // Instance
        StartGlobalElement(w, "Instance", "Expands a template as a child of the current element.");
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteStartElement("xs", "attribute", Xs);
        w.WriteAttributeString("name", "template");
        w.WriteAttributeString("type", "xs:string");
        w.WriteAttributeString("use", "required");
        WriteDocumentation(w, "Template name. Every other attribute is an override.");
        w.WriteEndElement();
        w.WriteStartElement("xs", "anyAttribute", Xs);
        w.WriteAttributeString("processContents", "lax");
        w.WriteEndElement();
        w.WriteEndElement(); // xs:complexType
        w.WriteEndElement(); // xs:element Instance

        // Component: type= alternatives pick the per-component attribute set.
        // The declared type is xs:anyType so every alternative type is validly
        // derived from it, and unknown component names still pass through.
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("name", "Component");
        w.WriteAttributeString("type", "xs:anyType");
        WriteDocumentation(w,
            "Canonical component node. The type= attribute selects a component " +
            "complex type from the alternatives below; unknown type names fall " +
            "back to xs:anyType.");

        // XSD 1.1 order: annotation, declared type, then alternatives.
        foreach (var model in models)
        {
            var test = BuildAlternativeTest(model);
            if (test is null) continue;

            w.WriteStartElement("xs", "alternative", Xs);
            w.WriteAttributeString("test", test);
            w.WriteAttributeString("type", model.SchemaTypeName);
            w.WriteEndElement();
        }

        w.WriteEndElement(); // xs:element Component

        // Terse dialect: <MeshComponent ... /> is the component type itself.
        foreach (var model in models)
        {
            if (!IsTerseComponent(model)) continue;
            w.WriteStartElement("xs", "element", Xs);
            w.WriteAttributeString("name", model.SimpleName);
            w.WriteAttributeString("type", model.SchemaTypeName);
            WriteDocumentation(w,
                $"Terse form of <Component type=\"{model.SimpleName}\">. " +
                "The tag name is resolved as the component type.");
            w.WriteEndElement();
        }

        // World root. Templates and elements may appear in any order; the parser
        // collects inline templates before it walks the elements.
        StartGlobalElement(w, "World", "Root document element. Also accepts WorldName=.");
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteStartElement("xs", "choice", Xs);
        w.WriteAttributeString("minOccurs", "0");
        w.WriteAttributeString("maxOccurs", "unbounded");
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Templates");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Element");
        w.WriteEndElement();
        w.WriteEndElement(); // xs:choice
        WriteAttribute(w, new AttrDecl("name", "xs:string", "World name. Defaults to World."));
        WriteAttribute(w, new AttrDecl("WorldName", "xs:string", "Alias for name=."));
        w.WriteEndElement(); // xs:complexType
        w.WriteEndElement(); // xs:element World

        // Templates
        StartGlobalElement(w, "Templates", "Inline template definitions. Ignored unless the parser has a template provider.");
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteStartElement("xs", "sequence", Xs);
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Template");
        w.WriteAttributeString("minOccurs", "0");
        w.WriteAttributeString("maxOccurs", "unbounded");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();

        StartGlobalElement(w, "Template", "A named subtree expanded by template= or <Instance>.");
        w.WriteStartElement("xs", "complexType", Xs);
        w.WriteStartElement("xs", "sequence", Xs);
        w.WriteStartElement("xs", "choice", Xs);
        w.WriteAttributeString("minOccurs", "0");
        w.WriteAttributeString("maxOccurs", "unbounded");
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Element");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Transform");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "TransformComponent");
        w.WriteEndElement();
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("ref", "Instance");
        w.WriteEndElement();
        foreach (var model in models)
        {
            if (!IsTerseComponent(model)) continue;
            w.WriteStartElement("xs", "element", Xs);
            w.WriteAttributeString("ref", model.SimpleName);
            w.WriteEndElement();
        }
        w.WriteEndElement(); // xs:choice
        w.WriteEndElement(); // xs:sequence
        w.WriteStartElement("xs", "attribute", Xs);
        w.WriteAttributeString("name", "name");
        w.WriteAttributeString("type", "xs:string");
        w.WriteAttributeString("use", "required");
        WriteDocumentation(w, "Template name. Lookup is case-sensitive.");
        w.WriteEndElement();
        w.WriteEndElement(); // xs:complexType
        w.WriteEndElement(); // xs:element Template
    }

    private static bool IsTerseComponent(ComponentModel model)
    {
        if (!model.SimpleNameIsUnique) return false;
        if (!model.SimpleName.EndsWith("Component", StringComparison.OrdinalIgnoreCase)) return false;
        return !ReservedElementNames.Contains(model.SimpleName);
    }

    private static string? BuildAlternativeTest(ComponentModel model)
    {
        var terms = new List<string>();
        var quote = (string s) => "'" + s.Replace("'", "''") + "'";

        terms.Add($"@type = {quote(model.FullName)}");
        terms.Add($"@typename = {quote(model.FullName)}");

        if (model.SimpleNameIsUnique)
        {
            terms.Add($"@type = {quote(model.SimpleName)}");
            terms.Add($"@typename = {quote(model.SimpleName)}");
        }

        foreach (var alias in model.Aliases)
        {
            terms.Add($"@type = {quote(alias)}");
            terms.Add($"@typename = {quote(alias)}");
        }

        return string.Join(" or ", terms);
    }

    private static void WriteLocalLeaf(XmlWriter w, string name, string type, string doc)
    {
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("name", name);
        w.WriteAttributeString("type", type);
        w.WriteAttributeString("minOccurs", "0");
        WriteDocumentation(w, doc);
        w.WriteEndElement();
    }

    private static void StartGlobalElement(XmlWriter w, string name, string doc)
    {
        w.WriteStartElement("xs", "element", Xs);
        w.WriteAttributeString("name", name);
        WriteDocumentation(w, doc);
    }

    private static void WriteAttribute(XmlWriter w, AttrDecl attr)
    {
        w.WriteStartElement("xs", "attribute", Xs);
        w.WriteAttributeString("name", attr.Name);
        w.WriteAttributeString("type", attr.XsdType);
        if (attr.Doc is { Length: > 0 })
            WriteDocumentation(w, attr.Doc);
        w.WriteEndElement();
    }

    private static void SimplePattern(XmlWriter w, string name, string pattern, string doc)
    {
        w.WriteStartElement("xs", "simpleType", Xs);
        w.WriteAttributeString("name", name);
        WriteDocumentation(w, doc);
        w.WriteStartElement("xs", "restriction", Xs);
        w.WriteAttributeString("base", "xs:string");
        w.WriteStartElement("xs", "pattern", Xs);
        w.WriteAttributeString("value", pattern);
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void SimpleUnion(XmlWriter w, string name, string memberTypes, string doc)
    {
        w.WriteStartElement("xs", "simpleType", Xs);
        w.WriteAttributeString("name", name);
        WriteDocumentation(w, doc);
        w.WriteStartElement("xs", "union", Xs);
        w.WriteAttributeString("memberTypes", memberTypes);
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void WriteDocumentation(XmlWriter w, string text)
    {
        w.WriteStartElement("xs", "annotation", Xs);
        w.WriteStartElement("xs", "documentation", Xs);
        w.WriteString(text);
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private sealed record AttrDecl(string Name, string XsdType, string? Doc);

    private sealed class ComponentModel
    {
        public required string FullName { get; init; }
        public required string SimpleName { get; init; }
        public required string SchemaTypeName { get; init; }
        public bool SimpleNameIsUnique { get; set; }
        public required List<AttrDecl> Attributes { get; init; }
        public required List<string> Aliases { get; init; }
        public required string Documentation { get; init; }
    }
}

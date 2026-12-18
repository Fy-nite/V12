# WorldML reference

> Last updated: 2026-11-29
>
> The complete authoring reference for the XML scene format: document shape,
> element and component dialects, every way a value can be written, transforms,
> templates, saving rules, and hot reload. Everything here is taken from
> `V12-Engine/WorldML/WorldMLParser.cs`, `WorldMLSerializer.cs` and
> `WorldTemplateProvider.cs`; when this file and the code disagree, the code is
> right and this file needs an edit.
>
> For how to attach C# to a loaded scene (property bindings, `SceneBinder`),
> read [`../V12-Engine/Docs/WORLDML_BINDINGS.md`](../V12-Engine/Docs/WORLDML_BINDINGS.md).
> WorldML itself contains no bindings.
>
> The machine-readable companion is [`worldml.xsd`](worldml.xsd), an XSD 1.1
> schema generated from every `ComponentBase` type. See section 13.

## 1. What it is

WorldML is the text format a scene is authored in and saved back to. One parse
produces a live tree of `Element` + `IComponent` objects:

```
XML text / file
  -> XmlDocument
  -> WorldMLParser.Parse            (elements, components, transforms, templates)
  -> Element tree
  -> World.AddElement / Element.AddChild
  -> WorldMLSerializer.Serialize    (back to XML for saving)
```

| File | Role |
|---|---|
| `WorldML/WorldMLParser.cs` | XML to a live graph. Three component dialects, templates, interpolation. |
| `WorldML/WorldMLSerializer.cs` | Live graph back to XML. Used by the Studio save path. |
| `WorldML/WorldTemplateProvider.cs` | Template store: inline `<Templates>`, a directory, or pak documents. |
| `Core/WorldLoader.cs` | Legacy `.v12world` ZIP layout (`world.xml` / `main.xml`, `templates/`). |
| [`worldml.xsd`](worldml.xsd) | XSD 1.1 schema for editors and validation, generated from every `ComponentBase` type. |

## 2. Document shape

```xml
<?xml version="1.0" encoding="utf-8"?>
<World name="Arena">
  <!-- elements -->
</World>
```

- The root may be `<World>` or any single element. The root's `name` (or
  `WorldName`) becomes the parsed root element's name and defaults to `"World"`.
- `Parse` returns an `Element` for the root, not a `World`. `SceneLoader` wraps
  it in a `World` and adds it to `GameRoot.Worlds`.
- A **fragment** (several top-level elements, no wrapper) is retried inside an
  implicit `<World>`. This retry is skipped when the text starts with `<?xml`,
  because a declaration cannot be nested.
- `<Templates>` at root level is always skipped during element parsing. Its
  contents are collected only when the parser has a `WorldTemplateProvider`
  (section 7).
- Attribute lookups are case-insensitive throughout, so `Name=` and `name=` both
  work. The one exception is the template provider's own `name` lookup, noted in
  section 7.

## 3. Elements

```xml
<Element name="Boss" description="Arena boss" uid="9f3a1c2e4b7d4a1f8c5e6b2a0d3f4e51">
  <Element name="Head" />
</Element>
```

| Attribute | Meaning |
|---|---|
| `name` | Element name. Used by `World.Find`, `SceneBinder`, and reference selectors. |
| `description` | Free text, authoring only. |
| `uid` | Optional pinned GUID. Survives renames and is the only stable identity across peers. |
| `template` | Expands a template as this element's children (section 7). |
| `type` | Legacy no-op. Ignored on elements; pick a component with `<Component type="…">`. |
| anything else | A `${key}` override for this element's template. Ignored when the element has no `template`. |

Child nodes are classified by tag name:

1. `<LocalTransform>` or `<Transform>`: a value block, never an element.
2. `<Instance>`: inline template expansion.
3. `TransformComponent` by tag or by `type`: legacy pose data, never attached.
4. A tag equal to `Component`, **or ending in `Component`** (case-insensitive):
   a component to attach.
5. Anything else: a nested element, parsed recursively.

The suffix rule is why `<SpinComponent Speed="2" />` works. The cost is that a
nested **element** whose name ends in "Component" must be written with an
explicit `<Element>` wrapper, or it will be parsed as a component:

```xml
<Element name="Rig">
  <Element name="ArmComponent" />   <!-- element, not a component -->
</Element>
```

An element keeps the transform it is given; every element owns its own pose.

## 4. Components

The component catalogue - type names, properties, defaults and units - is in
[`COMPONENT_REFERENCE.md`](COMPONENT_REFERENCE.md). This section covers the
WorldML syntax; that page covers what each component accepts.

### 4.1 Three equivalent dialects

```xml
<!-- 1. Canonical: type attribute -->
<Component type="MeshComponent" Shape="Box" Width="1" />

<!-- 2. Terse: the tag is the type -->
<MeshComponent Shape="Box" Width="1" />

<!-- 3. Legacy: Type child plus value children -->
<Component>
  <Type>MeshComponent</Type>
  <Shape>Box</Shape>
  <Width>1</Width>
</Component>
```

All three produce the same component. A fully qualified name
(`V12.Components.UI.ButtonComponent`) is accepted anywhere a type is accepted.

### 4.2 Type resolution order

1. `type` or `typename` attribute.
2. A `<Type>` child element.
3. The node's own tag name.
4. `ComponentTypeResolver.Resolve`, the live-script registry hook. This runs
   first on purpose: after a hot reload the old and new assemblies are both in
   the domain, and the registry knows which one is current.
5. A scan of every non-dynamic loaded assembly for an `IComponent` type whose
   simple or full name matches, case-insensitively.

If several types share a simple name, the first loaded match wins and a warning
names the winner and the alternatives, once per type name:

```text
[WorldMLParser] WARNING: component type 'ButtonComponent' is ambiguous; using
'V12.Components.ButtonComponent'. Use a fully qualified type name to pick: ...
```

If nothing matches, the component is skipped with a warning naming the parent
element. The usual cause is that the assembly defining the type has not been
loaded yet, so load gameplay assemblies before parsing.

### 4.3 Setting values

Values are applied in this order. Later sources win.

| # | Source | Applies to |
|---|---|---|
| 1 | `name` attribute | `ComponentBase.Name` only |
| 2 | Other attributes on the component node | public properties, then public scalar fields |
| 3 | `<Property name="X" value="1" />` children | same as above; `value` or the element's inner text |
| 4 | Direct leaf child elements, `<X>1</X>` | same as above; skipped when the child has element children |
| 5 | `<PropName><Value X="1" Y="2" Z="3" /></PropName>` | vectors, quaternions, colours (section 4.5) |
| 6 | `<PropName>...</PropName>` list blocks | `List<T>` properties (section 4.6) |
| 7 | `*Hint` attributes | reference fingerprints (section 4.7) |

`type`, `typename` and `name` are never treated as properties. Property names
are matched case-insensitively. Only writable members are considered.

Scalar conversion (`ConvertToType`):

| Target | Rule |
|---|---|
| `string` | copied as-is |
| enum | `Enum.Parse(..., ignoreCase: true)` |
| nullable | empty text becomes `null`, otherwise the underlying type |
| everything else | `Convert.ChangeType` with the invariant culture |

A conversion failure is logged and parsing continues with the member unset. So
`Width="wide"` produces a console error, not a failed load. A bad enum on a
non-nullable property reports `Error setting ...` for the same reason.

Note the field fallback: a public **scalar** field is written when no writable
property matches. Fields typed as an interface or `IComponent` are skipped, so
component references must live on properties.

### 4.4 Deferred component references

When the target property is an interface or an `IComponent` type (and not
`string`), the text is held and resolved after every component on that element
exists. The value is the target component's `name`:

```xml
<Component type="MeshComponent" name="mesh_data" Shape="Box" />
<Component type="MeshRendererComponent" Mesh="mesh_data" />
```

Resolution matches `comp.Name` case-insensitively and requires the type to be
assignable to the property. A miss logs a warning naming the element, the
component name and the property.

### 4.5 Complex values

`<PropName><Value .../></PropName>` is read for:

| Type | Attributes |
|---|---|
| `Vector2` | `X Y` |
| `Vector3` | `X Y Z` |
| `Vector4`, `Quaternion` | `X Y Z W` |
| `Color` | `R G B A` |
| `Prowl.Vector` `Float2/3/4`, `Double2/3/4`, `Int2/3/4`, its `Color` | whichever of the struct's own public members are named by attributes |

A `<PropName X="1" Y="2" Z="3" />` shorthand also works: the property node
itself is used when it carries `X`/`Y`/`Z`/`W`/`R`/`G`/`B`/`A` attributes.
Properties carrying `[BsonIgnore]` are skipped here.

`Color` has a heuristic worth knowing: a component channel is scaled by 255
only when the written value is within `0..1` **and the text contains a dot**.
`R="1"` means 1/255; `R="1.0"` means 255/255. Alpha defaults to 255.

This attribute form is not the way to write a whole vector in one string. A
single attribute such as `Position="1,2,3"` only reaches properties that are
`string` or a scalar; expose scalars, use `<LocalTransform>`, or add a dedicated
payload parser as `MeshComponent` does. Writing `<PropName>1,2,3</PropName>`
without a `<Value>` child logs a conversion error and leaves the property unset,
which is noisy rather than silently wrong.

### 4.6 List properties

`List<T>` properties can be filled three ways.

```xml
<!-- One attribute, split on ',' or ';' -->
<Component type="TabsComponent" Tabs="Amber,Bone,Slate" />

<!-- Text content, same split -->
<Component type="TabsComponent">
  <Tabs>Amber, Bone, Slate</Tabs>
</Component>

<!-- Child blocks of objects, plus nested lists -->
<Component type="V12.Components.UI.TableComponent">
  <Columns>
    <Item Header="Signal" Flex="2" />
    <Item Header="Live" Flex="1" />
  </Columns>
  <Rows>
    <Item>
      <Cells>
        <Item>Pulse</Item>
        <Item>0</Item>
      </Cells>
    </Item>
  </Rows>
</Component>
```

Rules:

- A block named after the property clears the list, then fills it.
- `List<string>` items come from each child's inner text.
- Other element types are created with a parameterless constructor, their
  attributes applied, nested list blocks applied recursively, then added.
- A bad scalar item is skipped; the rest of the list still loads.
- The `PropertyName="a,b"` attribute form only works for `List<string>` (for
  example `Tabs="a,b"`); it clears and repopulates the list, so it cannot append
  to an existing default.

### 4.7 References and hints

`ElementRef` and `ComponentRef` properties are created directly from the
attribute text as a selector, then resolved lazily against the owning world. The
`*Hint` attribute sets the reference's `Hint`, a fingerprint used only to rank
relink suggestions.

Selector syntax (`Core/References/ReferenceSelector.cs`):

| Selector | Means |
|---|---|
| `Door B` | unique element name anywhere in the scene |
| `Doors/Door B` | suffix path; `\` also separates |
| `Door B[2]` | second sibling named `Door B` |
| `@9f3a...` | explicit uid pin, kept verbatim across saves and renames |
| `Door B#PortalComponent` | first component of that type on the element |
| `Door B#frame` | component by its `name` attribute |
| `Door B#MeshRendererComponent[2]` | second component of that type |

`/ \ # @ [ ] %` inside a name are percent-escaped when a selector is written
(`#` becomes `%23`), so a name may contain selector punctuation.

The serializer writes the shortest selector that stays unambiguous: a bare name
when it is unique in the tree, otherwise a full path with `[n]` indices.

## 5. Special payloads

**SVG.** `SvgComponent` captures the raw inner XML of its node into
`SvgContent`, so an inline drawing is authored directly:

```xml
<SvgComponent>
  <svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="9" /></svg>
</SvgComponent>
```

**Custom meshes.** `MeshComponent` with `Shape="Custom"` reads vertex and index
children. `<vert>` or `<v>` takes `x`, `y`, `z`; `<tri>`, `<i>` or `<index>`
takes `a`/`v1`, `b`/`v2`, `c`/`v3`:

```xml
<MeshComponent Shape="Custom">
  <vert x="0" y="0" z="0" />
  <vert x="1" y="0" z="0" />
  <vert x="0" y="1" z="0" />
  <tri a="0" b="1" c="2" />
</MeshComponent>
```

Providing at least one vertex forces `Shape = Custom`.

## 6. Transforms

An element owns its pose. There is no `TransformComponent` to add.

```xml
<Element name="Crate">
  <LocalTransform>
    <Position>4,0.5,0</Position>
    <Rotation>0,45,0</Rotation>
    <Scale>1,1,1</Scale>
  </LocalTransform>
</Element>
```

- Position and Scale accept `x,y,z`, `(x, y, z)`, `[x; y; z]`, and
  whitespace-separated values. An unparsable value is silently ignored and the
  default survives, so a typo leaves the element at the origin rather than
  failing the load.
- Position defaults to `(0,0,0)`, Scale to `(1,1,1)`.
- **Rotation is three Euler values in degrees: `X` pitch, `Y` yaw, `Z` roll.**
  So `<Rotation>0,45,0</Rotation>` is a 45 degree yaw.
- A legacy four-value `x,y,z,w` quaternion is still read and normalized. An
  all-zero quaternion is treated as identity rather than as a degenerate
  rotation.
- A legacy `TransformComponent` node is read as pose data and is **never
  attached**. It also wins over a `<LocalTransform>` block on the same element,
  which matters when converting old files.
- Legacy axes: `x`, `y`, `z` for position; `rotationY` (or `rotation`) for yaw,
  `rotationX` for pitch, `rotationZ` for roll. Scale is always `1,1,1` in that
  dialect.

## 7. Templates and instancing

```xml
<World name="Arena">
  <Templates>
    <Template name="crate">
      <Element name="CrateBody">
        <Component type="MeshComponent" name="mesh_data" Shape="Box"
                   Width="${w}" Height="1" Depth="1" />
        <Component type="MeshRendererComponent" Mesh="mesh_data" />
      </Element>
    </Template>
  </Templates>

  <Element name="BossCrate" template="crate" w="2" />
</World>
```

- `template="name"` on an element expands the template **as that element's
  children**, before the element's own children are processed. The element keeps
  its own name and uid.
- `<Instance template="name" />` expands a template as a child of the current
  element. On an `Instance`, every attribute except `template` becomes an
  override, including `name`.
- On an element, the reserved attributes `name`, `description`, `uid` and
  `template` are **not** override keys. A template cannot receive an element
  name through `${...}`; use `Instance` or a fixed name in the template.
- `${key}` is replaced in attribute values and text. Keys are `\w+` only
  (letters, digits, underscore). A key with no override becomes the literal
  string `0`, so a typo produces `0`, not an empty string.
- Every `uid` in a cloned template subtree is stripped, so two instances can
  never share a pinned identity. Overrides cannot set one.
- A missing template logs a warning and expands nothing; the element still loads
  with whatever children it declares itself.
- Template names are looked up in a case-sensitive dictionary, and
  `WorldTemplateProvider.AddInline` / `AddDocument` read the root `name`
  attribute case-sensitively. Write `name=`, not `Name=`, on `<Template>` and on
  a template document root.

Where templates come from:

| Source | Behaviour |
|---|---|
| Inline `<Templates>` | Only collected when the parser's provider is a `WorldTemplateProvider`. A bare `new WorldMLParser()` ignores them. |
| `WorldTemplateProvider.LoadFromDirectory(dir)` | Each `*.xml` becomes a template named by its root `name`, falling back to the file name. |
| `AddDocument(doc, fallbackName)` | Pak-provided documents without extracting to disk. |
| `GameRoot.Templates` / registered `ITemplateProvider` | `SceneLoader` uses this, so `template=` works in runtime-loaded scenes. A pak loader registers its own provider from the pak's `templates/` folder. |

Template files live beside a world:

```
worlds/
  MyGame/
    world.xml
    templates/
      crate.xml
```

## 8. Loading

```csharp
var world = root.LoadSceneFromXml(xml, worldName: "Arena", select: true);
var world = root.LoadSceneFromFile("arena.worldml", select: true);
var world = root.LoadSceneFromResource("MyGame.Scenes.Arena.xml", select: true);
```

`SceneLoader` parses, creates a `World`, adds the parsed root, adds the world to
`GameRoot.Worlds`, and optionally selects it.

`WorldLoader.LoadFromArchive` handles the older `.v12world` ZIP layout: extract,
mount assets under `v12://{worldName}`, load `templates/`, parse `world.xml` or
`main.xml`. It is obsolete next to `V12.Pak`'s `.v12pak` loader.

## 9. Saving and round-trip rules

`WorldMLSerializer.Serialize(roots, worldName)` writes:

```xml
<World name="Arena">
  <Element name="Crate" uid="9f3a...">
    <LocalTransform>
      <Position>4,0.5,0</Position>
      <Rotation>0,45,0</Rotation>
      <Scale>1,1,1</Scale>
    </LocalTransform>
    <Component type="MeshComponent" Shape="Box" Width="1" Height="1" Depth="1" />
  </Element>
</World>
```

Written:

- Public writable properties whose values have a simple or representable form.
  `ISyncValue` members and `[BsonIgnore]` members are skipped.
- Simple values only: `string`, enums, `bool`, `float`, `double`, `int`,
  `uint`, `long`, `short`, `byte`, and nullables of those.
- Floats and doubles as `0.###` invariant; booleans as `True` / `False`.
- Null and empty strings are omitted.
- A `<LocalTransform>` block, only when the pose is not the default. Rotation is
  written as XYZ Euler degrees, so authors never hand-compute a quaternion.
- `uid` on an element or component only when it is pinned.
- A component `name=` only when it differs from the type's default name (the
  `Name` a component reports with no constructor run, else the type name minus
  `Component`). Named references depend on this, since deferred resolution
  matches on `Name`.
- `ElementRef` / `ComponentRef` as selectors, plus a `Hint` when one is set.
- Representable complex values as `<Prop><Value .../></Prop>`, skipping default
  values.
- Scalar lists (`List<string>`, `List<float>` and lists of other simple values)
  as a block named after the property with a comma-separated body, for example
  `<ParameterValues>0.4,0.9</ParameterValues>`. The parser reads that form back,
  so effect parameters and other simple lists survive a save. Lists of objects
  are still not written.

Never written:

- Runtime ids (`Id`, `EntityId`), owner, `Active`, `IsDirty`, `IsPersistent`.
- Render, mesh, material and transform interface properties, and the transform
  and light aliases that duplicate canonical fields. `LocalTransform` is a block,
  not a property.
- Audio, interaction and script runtime state (`IsPlaying`, `IsPaused`, `Key`,
  `Runtime`, `IsInitialized`, and the like).
- Components with `IsPersistent == false`.
- Element subtrees marked transient by `NonPersistentComponent` (editor gizmos). Subtrees marked by `LocalOnlyComponent` are written: that marker only excludes them from sync and runtime saves.
- Properties marked `[BsonIgnore]`, and `ISyncValue` members.

Consequences you will meet:

- A component that exposes only fields, or only complex values with no
  representable form, saves as an empty component with just its type.
- `MeshRendererComponent.Mesh` is `[BsonIgnore]`; the serializer writes its string
  companion and `OnAttach` relinks on load, falling back to the first compatible
  component when the name no longer matches.
- `Component type=` is written as a **short** type name. If two assemblies
  define the same simple name, the reload warns and picks the first. Author the
  fully qualified name to disambiguate, and expect the Studio save to shorten it
  back to the simple name next time the scene is saved.
- No ids are written, so `world://...` property-binding keys cannot survive a
  save. Rebind after load, or use `SceneBinder` by name/path/tag.

## 10. Hot reload

```csharp
var reloader = new WorldXmlHotReloader(world);
reloader.Initialize();

// each frame, on the main thread
reloader.Update();
```

- Put `WorldXmlSourceComponent` on an element and point `FilePath` at the
  WorldML file. `AutoReload = false` does a one-shot load with no watcher.
- A `FileSystemWatcher` enqueues changes and a 200 ms debounce collapses bursts.
- `Update()` re-parses and replaces the watched element's children on the
  calling thread.
- Reloaded elements are new objects with new runtime ids. Any id-based binding
  or cached id is stale; bind by name, path or tag instead.

## 11. Complete example

```xml
<?xml version="1.0" encoding="utf-8"?>
<World name="Foundry">

  <Templates>
    <Template name="lamp">
      <Element name="Lamp">
        <LocalTransform>
          <Position>${x},${y},${z}</Position>
        </LocalTransform>
        <PointLightComponent ColorR="1" ColorG="0.72" ColorB="0.35" Energy="${energy}" />
      </Element>
    </Template>
  </Templates>

  <Element name="Floor">
    <LocalTransform>
      <Scale>20,1,20</Scale>
    </LocalTransform>
    <MeshComponent Shape="Box" Width="1" Height="0.2" Depth="1" />
    <ColliderComponent Shape="Box" Width="1" Height="0.2" Depth="1" />
  </Element>

  <Element name="Lamps" template="lamp" x="4" y="3" z="-2" energy="2" />

  <Element name="Gate">
    <LocalTransform>
      <Position>0,1.5,6</Position>
      <Rotation>0,90,0</Rotation>
    </LocalTransform>
    <Component type="MeshComponent" name="gate_mesh" Shape="Box" Width="3" Height="3" Depth="0.2" />
    <Component type="MaterialComponent" AlbedoTexture="textures/rust.png" Roughness="0.7"
               EmissionR="0.15" EmissionG="0.04" EmissionB="0.01" EmissionEnergy="1.5" />
  </Element>

  <Element name="Console">
    <LocalTransform>
      <Position>-3,1,5</Position>
    </LocalTransform>
    <Component type="V12.Components.UI.TableComponent">
      <Columns>
        <Item Header="Signal" Flex="2" />
        <Item Header="Live" Flex="1" />
      </Columns>
      <Rows>
        <Item>
          <Cells>
            <Item>Pressure</Item>
            <Item>1.02</Item>
          </Cells>
        </Item>
      </Rows>
    </Component>
    <!-- GateLinkComponent is a game component whose Gate property is an ElementRef -->
    <Component type="GateLinkComponent" Gate="Gate" GateHint="produces rust" />
  </Element>

</World>
```

`GateLinkComponent` stands in for a game-defined component. `Gate` is an
`ElementRef`, and `Gate` is a unique element name here, so the bare-name selector
is written back on save. If a second `Gate` appeared, the serializer would write
a path with an index instead.

## 12. Field notes

Things that have caught people out, in rough order of frequency.

- **A component type that is not loaded yet** parses as nothing but a warning.
  Load gameplay assemblies before `Parse`.
- **Rotation is degrees, not radians, and the order is pitch, yaw, roll**
  (`X`, `Y`, `Z`). A yaw of 90 is `0,90,0`.
- **One attribute cannot carry a vector.** `Position="1,2,3"` does nothing
  unless the property is a string. Use `<LocalTransform>` or a `<Value>` block.
- **`R="1"` and `R="1.0"` are different colours** (1/255 vs 255/255). Prefer
  integers over `0..255` or explicit two-decimal floats.
- **Template keys are case-sensitive and missing keys become `0`.**
- **Reserved element attributes cannot be template keys** (`name`,
  `description`, `uid`, `template`).
- **A nested element named `SomethingComponent` needs `<Element>`** or it is
  parsed as a component.
- **Component refs resolve by `name`, after the whole element is built**, so a
  reference written earlier in the node is fine, but a reference to a component
  on a *different* element is not a thing here. Use `ElementRef` (optionally
  with a `#Component` qualifier) instead.
- **Public fields work for scalars, not for component refs.** Put refs on
  properties.
- **The serializer drops properties with no simple or representable form.** If a
  field vanishes from a saved scene, that is usually why.
- **Hot reload replaces elements with new ids.** Prefer name/path/tag binding.
- **`<Templates>` is ignored without a `WorldTemplateProvider`.** Register one on
  `GameRoot` or pass one to the parser.
- **`Parse` returns the root `Element`, not a `World`.** Use `SceneLoader`, or
  create the `World` and add the parsed root yourself.

## 13. Schema and validation

[`worldml.xsd`](worldml.xsd) is an XSD 1.1 schema generated from the live engine
assemblies. It describes the root, element, transform, template and component
grammar, and carries one complex type per `ComponentBase` subclass so editors
can offer completion and flag a misspelled property or a bad scalar value.

- `type="..."` is dispatched with XSD 1.1 `xs:alternative`, so the canonical
  `<Component type="MeshComponent" ...>` form validates against that component's
  own attributes. The terse `<MeshComponent ...>` form validates too.
- Unknown component types fall back to `xs:anyType`. A game pak that adds a
  component still validates; it just does not get attribute checking until the
  schema is regenerated with that assembly.
- Component child blocks (`<Value>`, `<Items>`, SVG, mesh vertices) are skipped
  on purpose. The schema checks attributes and scalar values, not payload shape.
- Component attributes are accepted in the serializer's PascalCase and the
  camelCase spelling older templates use (`ColorR` and `colorR`). The parser is
  fully case-insensitive, but the schema lists only those two spellings, so an
  unusual casing such as `COLORR` still fails validation.
- Element attributes are strict: `name`, `description`, `uid`, `template`, and
  the legacy no-op `type`. When `template=` is present, any other attribute is a
  `${key}` override.
- The schema follows the parser rather than the serializer, so input aliases
  such as `MeshRendererComponent.Mesh` validate even though a save writes
  `MeshTargetName` instead.
- XSD 1.1 is required. `System.Xml.Schema` in .NET implements XSD 1.0 only, so
  validate in an editor or validator that understands 1.1.

Regenerate after adding or changing a component:

```powershell
dotnet run --project tools/WorldMLSchemaGen -- --out Docs/worldml.xsd
```

The generator probes the Release output of the engine modules, so build them
first (`dotnet build V12.All/V12.All.csproj -c Release` builds the set). Pass
`--probe <dir>` to include game assemblies that define their own components.

## 14. Related docs

- [`../V12-Engine/Docs/WORLDML_BINDINGS.md`](../V12-Engine/Docs/WORLDML_BINDINGS.md):
  the three binding systems and how to attach code
- [`GAMEPAK_PROJECTS.md`](GAMEPAK_PROJECTS.md): where `world.xml` and
  `templates/` sit inside a game pak
- [`SCENE_SWITCHING.md`](SCENE_SWITCHING.md): loading, focusing and unloading
  worlds, template-built worlds
- [`BUILDING_GAMES.md`](BUILDING_GAMES.md): the gameplay cheatsheet
- [`worldml.xsd`](worldml.xsd): XSD 1.1 schema for editors and validation
- `../V12-Engine/Docs/WorldML.tex`: the original format paper

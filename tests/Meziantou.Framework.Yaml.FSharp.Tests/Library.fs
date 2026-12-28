namespace Meziantou.Framework.Yaml.FSharp.Tests

type public Color =
    | Red
    | Green
    | Null

type public Shape =
    | Empty
    | Circle of radius: float
    | Rectangle of width: float * length: float
    | Pair of int * string
    | Tagged of name: string * color: Color option
    | Group of Shape list

[<Struct>]
type public Measure =
    | Meters of meters: int
    | Feet of feet: int * inches: int
    | Unknown

[<CompilationRepresentation(CompilationRepresentationFlags.UseNullAsTrueValue)>]
type public Lookup =
    | Missing
    | Found of string

type public PrivateUnion = private PrivateUnion of string

module public PrivateUnions =
    let create value = PrivateUnion value

type public CollectionsModel =
    { Numbers: int list
      Names: Set<string>
      Counts: Map<string, int>
      Labels: Map<int, string list> }

type public OptionsModel =
    { Id: int
      Count: int option
      Name: string option
      Size: int voption
      Tags: string list option }

type public Drawing =
    { Color: Color
      Shapes: Shape list
      Measure: Measure
      Lookups: Lookup list }

type public NestedOption = { Value: int option option }

module public Factory =
    let collections =
        { Numbers = [ 3; 1; 2 ]
          Names = Set [ "b"; "a" ]
          Counts = Map [ ("x", 1); ("y", 2) ]
          Labels = Map [ (1, [ "a"; "b" ]); (2, []) ] }

    let emptyCollections =
        { Numbers = []
          Names = Set.empty
          Counts = Map.empty
          Labels = Map.empty }

    let someOptions =
        { Id = 1
          Count = Some 3
          Name = Some "null"
          Size = ValueSome 0
          Tags = Some [ "a" ] }

    let noOptions =
        { Id = 1
          Count = None
          Name = None
          Size = ValueNone
          Tags = None }

    let someNull: OptionsModel = { noOptions with Name = Some Unchecked.defaultof<string> }

    let nestedOption = { Value = Some None }

    let drawing =
        { Color = Null
          Shapes =
            [ Empty
              Circle 1.5
              Rectangle(1.0, 2.0)
              Pair(1, "a")
              Tagged("x", Some Red)
              Tagged("y", None)
              Group [ Circle 1.0; Empty ] ]
          Measure = Feet(5, 11)
          Lookups = [ Missing; Found "a" ] }

    let measures = [| Meters 3; Unknown |]
    let shapeWithNaming = Tagged("x", None)

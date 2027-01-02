// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.React

open System

/// What a mounted instance hands the instance that replaces it on a hot reload: its model, the last sequence it
/// used, and the shape of its model's type.
type Carried = {
    Model: obj
    Sequence: int64
    Shape: string
}

/// Hot reload (DECISIONS.md D29.7). A mount that names a key registers itself under it; a later mount under the same
/// key (the application's entry module run again by the bundler) unmounts the registered instance and takes its
/// model, and resumes from it when the model's type has the shape it had, or starts fresh from `Init` when it does
/// not. Compiled only under `DEBUG`: Fable defines it in watch mode (the development server) and not in a build,
/// whose default configuration is Release, so a production bundle carries none of this. In a build without
/// `DEBUG` every function here is the inert one at the bottom, and `Marker`, the string the gate looks for in a
/// production bundle, appears nowhere in it.
module HotReload =

#if DEBUG
    open System.Collections.Generic
    open Microsoft.FSharp.Reflection

    /// The registry's name, and the string a production bundle must not carry.
    [<Literal>]
    let Marker = "fuaran-mvu-react:hot-reload"

    /// Whether this build carries hot reload.
    let enabled = true

    // The registry: key to the registered instance's dispose. In the browser it lives on `globalThis`, so it
    // survives a reload that evaluates this module again.
    let private registry: Dictionary<string, unit -> Carried> =
#if FABLE_COMPILER
        let slot: obj = Fable.Core.JsInterop.emitJsExpr Marker "globalThis[$0]"

        if isNull slot then
            let fresh = Dictionary<string, unit -> Carried>()
            Fable.Core.JsInterop.emitJsStatement (Marker, fresh) "globalThis[$0] = $1"
            fresh
        else
            unbox slot
#else
        Dictionary<string, unit -> Carried>()
#endif

    // How many instantiations of one generic type are read on the way down to another of it. Every level of
    // `Nest<'a> = Deeper of Nest<'a * 'a>` is a new one, so only a limit ends it; by the second instantiation its
    // definition has been read with two arguments, and a further one differs in its arguments, which are still read.
    let private instantiations = 4

    /// The shape of a model's type: its name, then its element type if it is an array, its arguments if it is generic
    /// (a tuple, a list, an option and a map are), its fields if it is a record and its cases with their fields if it
    /// is a union, each type in turn. A type is read where it is first met and named wherever it is met again, which
    /// ends a type that refers to itself and reads each type once. Two builds whose model types have one shape can
    /// carry a model from one to the other. What a shape does not see is in DECISIONS.md D57.5.
    let shapeOf (t: Type) : string =
        let after (c: string) (s: string) = s.Substring(s.LastIndexOf c)

        // The name without its arguments, which both hosts write after a bracket, each in its own way.
        let baseOf (t: Type) =
            let name = t.FullName

            match name.IndexOf "[" with
            | -1 -> name
            | i -> name.Substring(0, i)

        let fieldsOf (each: Type -> string) (fields: Reflection.PropertyInfo[]) =
            fields
            |> Array.map (fun f -> f.Name + ":" + each f.PropertyType)
            |> String.concat ";"

        let argumentsOf (each: Type -> string) (t: Type) =
            if t.IsGenericType then
                "[" + (t.GetGenericArguments() |> Array.map each |> String.concat ",") + "]"
            else
                ""

        // What tells a type from every other. An anonymous record has no name under Fable, so its fields are its name.
        let rec nameOf (t: Type) : string =
            if t.IsArray then
                nameOf (t.GetElementType()) + after "[" t.Name
            elif t.FullName = "" then
                "{" + fieldsOf nameOf (FSharpType.GetRecordFields t) + "}"
            else
                baseOf t + argumentsOf nameOf t

        let met = HashSet<string>()

        let rec shape (above: string list) (t: Type) : string =
            let name = nameOf t

            if met.Contains name then
                name
            elif t.IsArray then
                met.Add name |> ignore
                shape above (t.GetElementType()) + after "[" t.Name
            else
                let definition = baseOf t

                let above, readable =
                    if t.IsGenericType then
                        let read = above |> List.filter ((=) definition) |> List.length
                        definition :: above, read < instantiations
                    else
                        above, true

                // One that is not read here is still to be read if it is met higher up.
                if readable then
                    met.Add name |> ignore

                let arguments = argumentsOf (shape above) t

                let body =
                    if not readable then
                        ""
                    elif FSharpType.IsRecord t then
                        "{" + fieldsOf (shape above) (FSharpType.GetRecordFields t) + "}"
                    elif FSharpType.IsUnion t then
                        FSharpType.GetUnionCases t
                        |> Array.map (fun c -> c.Name + "(" + fieldsOf (shape above) (c.GetFields()) + ")")
                        |> String.concat "|"
                        |> sprintf "<%s>"
                    else
                        ""

                definition + arguments + body

        shape [] t

    /// Take the instance registered under `key`: unmount it and answer what it carried, or `None` if nothing is
    /// registered.
    let take (key: string) : Carried option =
        match registry.TryGetValue key with
        | true, dispose ->
            registry.Remove key |> ignore
            Some(dispose ())
        | _ -> None

    /// Register an instance's dispose under `key`.
    let register (key: string) (dispose: unit -> Carried) : unit = registry[key] <- dispose

    /// Drop the registration under `key` if it is still `dispose`'s: an instance unmounted by the application.
    let forget (key: string) (dispose: unit -> Carried) : unit =
        match registry.TryGetValue key with
        | true, registered when obj.ReferenceEquals(registered, dispose) -> registry.Remove key |> ignore
        | _ -> ()
#else
    /// Whether this build carries hot reload: not in this one.
    let enabled = false

    /// No shape is read in a build without hot reload.
    let shapeOf (_: Type) : string = ""

    /// Nothing is ever registered.
    let take (_: string) : Carried option = None

    let register (_: string) (_: unit -> Carried) : unit = ()

    let forget (_: string) (_: unit -> Carried) : unit = ()
#endif

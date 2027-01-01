# Build and test a counter component

Start with an integer, send one message and check the text a user would
see. A string view keeps the entire example in F# Interactive. You do
not need a window, browser or message loop.

## Run the example

Save this as `first.fsx`. With the .NET 10 SDK installed, run
`dotnet fsi --exec first.fsx` from the same directory. The first run needs
access to NuGet to restore the package version pinned below.

```fsharp
#r "nuget: Fuaran.MVU, 0.6.0"

open Fuaran.MVU

type Msg = Add of int | Reset

let update msg count =
    match msg with
    | Add n -> count + n, []
    | Reset -> 0, []

let counter: Component<unit, int, Msg, unit, unit, string> =
    Component.plain
        (fun () -> 0, [])
        update
        (fun _ -> Map.empty)
        (sprintf "Count: %d")

let initial, _ = counter.Init ()
let stamp: Stamp = { At = 1000L; Sequence = 1L; Seed = 42UL }
let next, steps = counter.Update stamp (Add 3) initial
let view = counter.View next

if view <> "Count: 3" || not (List.isEmpty steps) then
    failwith "Unexpected counter update"

printfn "%s" view
```

Expected output

```text
Count: 3
```

## Read the result

The counter starts at zero. Sending `Add 3` returns a new count of three and an empty list of steps. The empty list means there’s no further work to do. The count has still changed, and passing the new value to `View` produces `Count: 3`.

Try adding `printfn "%s" (counter.View initial)` at the end of the example. You’ll see `Count: 0` on the second line because `Update` returned a new value and left the original one unchanged.

## Follow the data through the component

| Function | Role in this counter |
| --- | --- |
| `Init` | Accepts `()` and returns the initial model, `0`, with no steps. |
| `Update` | Accepts a stamp, message and model. Returns the next model and the steps the host should perform. |
| Resources function | Describes what should stay active for the current model. `Map.empty` requests no ongoing resources. |
| `View` | Formats the model as text without changing it. |

The runtime normally supplies a stamp for each update. The fixed values
make this direct call deterministic. `Component.plain` adapts a function
that needs only the message and model, so `update` never reads the stamp.

## Introduce a host when you need a loop

Here you explicitly pass the next model to the view. In an application a
host can queue messages, keep the current model, perform steps and manage
resources as the model changes. For example, an individual save request
can be a step, while a subscription that should last as long as a screen
is visible belongs in the resource map.

Keep direct tests for the pure transitions. For the next layer, see
[Running an application on the runtime](../README.md#running-an-application-on-the-runtime).

[Back to the package overview](../README.md)

namespace Meziantou.Framework.FSharpTests

type public Say() =
    member this.int32 =
        async {
            let! _ = System.Threading.Tasks.Task.Delay(15) |> Async.AwaitTask
            return 42
        }

    member this.dummyUnit =
        async {
            let! _ = System.Threading.Tasks.Task.Delay(15) |> Async.AwaitTask
            ()
        }

    member this.taskUnit =
        task {
            do! System.Threading.Tasks.Task.Delay(15)
        }

    member this.valueTaskUnit =
        System.Threading.Tasks.ValueTask<unit>(this.taskUnit)

    member this.failingTaskUnit : System.Threading.Tasks.Task<unit> =
        task {
            do! System.Threading.Tasks.Task.Delay(15)
            invalidOp "failed"
        }

module Examples.Build.Program

open System
open System.IO
open Ranvier.Build
open Ranvier.Build.Recipes
open Ranvier.Build.Tui

let rec findRoot (dir: DirectoryInfo) =
    if File.Exists (Path.Combine (dir.FullName, "Ranvier.Examples.slnx")) then
        dir.FullName
    elif isNull dir.Parent then
        failwith "Cannot find the Ranvier.Examples checkout"
    else
        findRoot dir.Parent

let root = findRoot (DirectoryInfo (AppContext.BaseDirectory))
let solution = "Ranvier.Examples.slnx"

let restore =
    Dotnet.Stages.restore
        { Root = root
          Solution = solution
          IsolateTools = false }
    |> Stage.whenNot Dotnet.Opts.quick "quick mode"

let build =
    Dotnet.Stages.build
        { Projects = [ solution ]
          ExtraArgs = [ "-v"; "q" ] }

let files directories pattern =
    [ for dir in directories do
          for file in Directory.EnumerateFiles (Path.Combine (root, dir), pattern, SearchOption.AllDirectories) do
              let path = Path.GetRelativePath(root, file).Replace ('\\', '/')
              let segments = path.Split ('/')

              if
                  not (
                      segments
                      |> Array.exists (fun x -> x = "obj" || x = "bin" || x = "fable-modules")
                  )
                  && Path.GetFileName (path) <> "AssemblyInfo.fs"
              then
                  yield path ]

let formatFSharp =
    Dotnet.Stages.fantomas
        { Root = root
          Paths = files [ "src"; "tests"; "Build" ] "*.fs"
          BatchMaxChars = Dotnet.DefaultBatchMaxChars }

let formatCSharp =
    stage "format C# source" {
        let! dry = Dotnet.Opts.dryFormat

        Cmd.exec
            "dotnet"
            ([ "format"; "whitespace"; "--folder"; "--include" ]
             @ files [ "src"; "tests" ] "*.cs"
             @ (if dry then [ "--verify-no-changes" ] else []))
    }

let tests =
    stage "run tests" {
        let! config = Dotnet.Opts.configuration

        for p in files [ "tests" ] "*.*proj" do
            Cmd.exec "dotnet" [ "test"; p; "-c"; config; "-v"; "q" ]
    }
    |> Stage.whenNot Dotnet.Opts.skipTests "tests skipped"

let scenario name label project args =
    command name {
        description label

        stage "run application" {
            let! config = Dotnet.Opts.configuration

            Cmd.exec
                "dotnet"
                ([ "run"; "--project"; "src/Ranvier.Examples." + project; "-c"; config ]
                 @ args)
        }
    }

let replay =
    stage "verify shop replay" {
        cmd $"dotnet build src/Ranvier.Examples.ShopReplay -c Release -p:RanvierTrace=false"
        cmd $"dotnet build src/Ranvier.Examples.ShopReplay -c Debug -p:RanvierTrace=true"
        proc { return Replay.verify root }
    }

[<EntryPoint>]
let main argv =
    runCli argv {
        cliName "build"
        description "Build and verify the Ranvier examples"
        workdir root
        tui
        command "tools" { stage "restore tools" { cmd $"dotnet tool restore" } }

        command "build" {
            description "Build the solution"
            restore
            build
        }

        command "test" {
            alias "tests"
            description "Run the model, binding and desktop tests"
            restore

            let shouldFormat =
                Input.map2 (||) (Opt.flag "--format" |> Opt.alias "-f") Dotnet.Opts.dryFormat

            formatFSharp
            |> Stage.whenInput shouldFormat "formatting disabled"

            formatCSharp
            |> Stage.whenInput shouldFormat "formatting disabled"

            tests
        }

        command "format" {
            alias "apply-style"
            description "Format or check F# and C# sources"
            restore
            formatFSharp
            formatCSharp
        }

        scenario "run-fsharp-console" "Run the F# core workflow" "FSharp.Console" []
        scenario "run-csharp-console" "Run the C# core workflow" "CSharp.Console" []
        scenario "run-data-console" "Run the CSV repair and export workflow" "FSharp.Console" [ "--"; "data" ]
        scenario "run-elmish-console" "Run the Elmish expense review workflow" "FSharp.Console" [ "--"; "elmish" ]
        scenario "run-fsharp-desktop" "Run the F# Avalonia editor" "FSharp.Desktop" []
        scenario "run-csharp-desktop" "Run the C# Avalonia editor" "CSharp.Desktop" []

        command "verify-intros" {
            stage "run intro scenarios" {
                cmd $"dotnet run --no-build -c Release --project src/Ranvier.Examples.FSharp.Console -- intro"
                cmd $"dotnet run --no-build -c Release --project src/Ranvier.Examples.CSharp.Console -- intro"
            }
        }

        command "verify-shop-replay" { replay }

        command "xml-doc-audit" {
            description "Audit F# XML documentation with the repository SDK's F# compiler service"

            stage "inspect documentation" {
                let flag name =
                    Opt.flag name
                    |> Input.map (fun enabled -> if enabled then [ name ] else [])

                let combine a b c = a @ b @ c

                let modes =
                    Input.map3 combine (flag "--compiler") (flag "--check") (flag "--include-generated")

                let comparison =
                    Opt.stringOption "--against"
                    |> Input.map (
                        Option.toList
                        >> List.collect (fun file -> [ "--against"; file ])
                    )

                let arguments = Input.map3 combine (flag "--docs") comparison (Arg.strings "paths")
                let! args = Input.map2 (@) modes arguments

                Cmd.exec
                    "dotnet"
                    ([ "run"; "--project"; "tools/XmlDocAudit"; "-c"; "Release"; "--" ]
                     @ args)
            }
        }

        command "verify-dependencies" { stage "verify dependency sources" { proc { return Replay.verifySubmodule root } } }
    }

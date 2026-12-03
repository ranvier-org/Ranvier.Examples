module Examples.Build.Replay

open System
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open System.Text.Json.Nodes

let private invoke workingDirectory succeeds program args =
    let info =
        ProcessStartInfo (
            program,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        )

    for arg in args do
        info.ArgumentList.Add arg

    use child = Process.Start info
    let output = child.StandardOutput.ReadToEndAsync ()
    let error = child.StandardError.ReadToEndAsync ()
    child.WaitForExit ()
    let result = output.Result + error.Result

    if (child.ExitCode = 0) <> succeeds then
        failwith (
            "Unexpected exit for "
            + String.concat " " (program :: args)
            + Environment.NewLine
            + result
        )

    result

let private requireText (expected: string) (actual: string) =
    if not (actual.Contains (expected, StringComparison.Ordinal)) then
        failwith (
            "Expected "
            + expected
            + Environment.NewLine
            + actual
        )

let private fingerprint path =
    Directory.GetFiles (path, "*", SearchOption.AllDirectories)
    |> Seq.map (fun p -> Path.GetRelativePath (path, p), Convert.ToHexString (SHA256.HashData (File.ReadAllBytes p)))
    |> Map.ofSeq

let verify root =
    let project = Path.Combine (root, "src/Ranvier.Examples.ShopReplay")

    let app config mode path succeeds =
        let dll =
            Path.Combine (project, "bin", config, "net10.0", "Ranvier.Examples.ShopReplay.dll")

        invoke root succeeds "dotnet" [ dll; mode; path ]

    let temporary = Directory.CreateTempSubdirectory ("ranvier-shop-tests-")

    try
        let incident = Path.Combine (temporary.FullName, "incident")

        app "Release" "capture" incident true
        |> requireText "production tracing=false"

        let checkpoint = Path.Combine (incident, "checkpoint")
        let original = fingerprint checkpoint

        let traces =
            Array.init 3 (fun _ ->
                app "Debug" "replay" incident true
                |> requireText "5 observations match; live calls=0; tracing=true"

                File.ReadAllText (Path.Combine (incident, "replay-why.txt"))
                |> requireText "shipping"

                File.ReadAllText (Path.Combine (incident, "replay-snapshot.txt"))
                |> requireText "checkout"

                File.ReadAllBytes (Path.Combine (incident, "replay-trace.jsonl")))

        if traces |> Array.exists ((<>) traces[0]) then
            failwith "Trace changed between replay processes"

        if fingerprint checkpoint <> original then
            failwith "Replay changed checkpoint"

        let failure = Path.Combine (temporary.FullName, "failure")

        app "Release" "capture-failure" failure true
        |> ignore

        app "Debug" "replay" failure true
        |> requireText "5 observations match; live calls=0"

        app "Debug" "capture" (Path.Combine (temporary.FullName, "wrong-mode")) false
        |> requireText "untraced Release"

        app "Release" "replay" incident false
        |> requireText "requires Debug"

        app "Release" "capture" incident false |> ignore

        for kind in [ "truncated"; "sequence"; "codec"; "observation"; "checkpoint" ] do
            let damaged = Path.Combine (temporary.FullName, kind)

            for source in Directory.GetFiles (incident, "*", SearchOption.AllDirectories) do
                let dest = Path.Combine (damaged, Path.GetRelativePath (incident, source))

                Directory.CreateDirectory (Path.GetDirectoryName dest)
                |> ignore

                File.Copy (source, dest)

            let journal = Path.Combine (damaged, "journal.jsonl")

            let rows =
                File.ReadAllLines journal
                |> Array.map (fun line -> JsonNode.Parse (line))

            let mutable length = rows.Length

            match kind with
            | "truncated" -> length <- length - 1
            | "sequence" ->
                let row = rows[length - 2]
                row["Seq"] <- JsonValue.Create (row["Seq"].GetValue<int> () + 10)
            | "codec" ->
                let row =
                    Array.findBack (fun (row: JsonNode) -> row["Kind"].GetValue<string> () = "Settle") rows

                row["Codec"] <- JsonValue.Create ("incompatible")
            | "observation" ->
                let path = Path.Combine (damaged, "capture.json")
                let manifest = JsonNode.Parse (File.ReadAllText path)
                let observations = manifest["Observations"].AsArray ()
                let last = observations[observations.Count - 1]
                last["Total"] <- JsonValue.Create (last["Total"].GetValue<int> () + 1)
                File.WriteAllText (path, manifest.ToJsonString ())
            | _ -> Directory.Delete (Path.Combine (damaged, "checkpoint"), true)

            File.WriteAllLines (
                journal,
                rows
                |> Seq.take length
                |> Seq.map (fun row -> row.ToJsonString ())
            )

            app "Debug" "replay" damaged false |> ignore

        Console.WriteLine ("Shop replay verification passed.")
    finally
        temporary.Delete (true)

let verifySubmodule root =
    let result =
        invoke root true "git" [ "-C"; "external/Ranvier"; "status"; "--porcelain" ]

    if not (String.IsNullOrWhiteSpace result) then
        failwith ("Ranvier submodule changed: " + result)

    invoke root true "git" [ "submodule"; "status" ]
    |> Console.WriteLine

module Examples.XmlDocAudit.Program

let rec split flags against paths (arguments:string list) =
    match arguments with
    | "--against" :: original :: rest -> split flags (Some original) paths rest
    | a :: rest when a.StartsWith "--" -> split (a :: flags) against paths rest
    | p :: rest -> split flags against (p :: paths) rest
    | [] -> flags, against, List.rev paths

[<EntryPoint>]
let main argv =
    let flags, against, paths = split [] None [] (List.ofArray argv)
    let has flag = List.contains flag flags

    if has "--docs" then
        XmlDocAudit.sourcesUnder (has "--include-generated") paths
        |> List.iter (XmlDocAudit.docListing >> printfn "%s")
        0
    else
        let changes =
            match against, paths with
            | Some original, [ edited ] -> XmlDocAudit.codeChanges original edited
            | Some _, _ -> failwith "--against takes exactly one edited file"
            | None, _ -> []
        let findings = changes @ XmlDocAudit.auditWith (has "--compiler") (has "--include-generated") paths
        printfn "%s" (XmlDocAudit.report findings)
        if against.IsSome && changes.IsEmpty then printfn "comment-only: no code lines differ from %s" against.Value
        if has "--check" && not findings.IsEmpty then 1 else 0

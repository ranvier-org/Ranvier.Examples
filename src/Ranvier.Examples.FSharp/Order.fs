namespace Ranvier.Examples.FSharp

open System
open System.Globalization
open Ranvier
open Ranvier.CE

/// <summary>A submitted order whose amounts remain fixed after later edits.</summary>
type OrderConfirmation =
    { Quantity: int
      UnitPrice: decimal
      DiscountPercent: decimal
      Delivery: bool
      Address: string
      Total: decimal }

/// <summary>Editable order pricing and validation owned by a nested reactive scope.</summary>
/// <param name="graph">An existing graph used on its owning thread; the caller retains its lifetime.</param>
type OrderModel(graph: Graph) =
    let (owner,
         quantity,
         unitPrice,
         percent,
         delivery,
         address,
         addressError,
         errors,
         subtotal,
         discount,
         deliveryCost,
         total,
         canSubmit,
         summary,
         confirmation) =
        graph {
            return
                root {
                    let! owner = root.owner
                    let quantity = signal { return 2 }
                    let price = signal { return 25m }
                    let percent = signal { return 0m }
                    let delivery = signal { return false }
                    let address = signal { return "" }
                    let confirmation: Signal<OrderConfirmation option> = signal { return None }

                    let addressError =
                        memo {
                            let! needsAddress = delivery

                            if needsAddress then
                                let! location = address

                                return
                                    if String.IsNullOrWhiteSpace location then
                                        Some "Enter a delivery address."
                                    else
                                        None
                            else
                                return None
                        }

                    let errors =
                        memo {
                            let! units = quantity
                            and! unitPrice = price
                            and! discountPercent = percent
                            and! addressMessage = addressError

                            return
                                [ if units < 1 || units > 1000 then
                                      "Quantity", "Quantity must be between 1 and 1000."
                                  if unitPrice < 0.01m || unitPrice > 10000m then
                                      "UnitPrice", "Unit price must be between 0.01 and 10000."
                                  if discountPercent < 0m || discountPercent > 50m then
                                      "DiscountPercent", "Discount must be between 0 and 50 percent."
                                  match addressMessage with
                                  | Some message -> "Address", message
                                  | None -> () ]
                        }

                    let subtotal =
                        memo {
                            let! units = quantity
                            and! unitPrice = price

                            return
                                if
                                    units >= 1
                                    && units <= 1000
                                    && unitPrice >= 0.01m
                                    && unitPrice <= 10000m
                                then
                                    decimal units * unitPrice
                                else
                                    0m
                        }

                    let discount =
                        memo {
                            let! d = percent

                            if d >= 0m && d <= 50m then
                                let! amount = subtotal
                                return Decimal.Round (amount * d / 100m, 2, MidpointRounding.AwayFromZero)
                            else
                                return 0m
                        }

                    let deliveryCost =
                        memo {
                            let! ships = delivery

                            if ships then
                                let! gross = subtotal
                                and! saving = discount
                                return if gross - saving < 100m then 7.50m else 0m
                            else
                                return 0m
                        }

                    let canSubmit =
                        memo {
                            let! messages = errors
                            return List.isEmpty messages
                        }

                    let total =
                        memo {
                            let! valid = canSubmit

                            if valid then
                                let! gross = subtotal
                                and! saving = discount
                                and! shipping = deliveryCost
                                return Some (gross - saving + shipping)
                            else
                                return None
                        }

                    let summary =
                        memo {
                            let! payable = total
                            and! validation = errors
                            and! units = quantity
                            and! unitPrice = price
                            and! discountPercent = percent

                            let amount =
                                match payable with
                                | Some value -> value.ToString ("F2", CultureInfo.InvariantCulture)
                                | None -> "unavailable"

                            let messages = validation |> List.map snd |> String.concat " "

                            return
                                (sprintf
                                    "Quantity %d; unit price %s; discount %M%%; total %s. %s"
                                    units
                                    (unitPrice.ToString ("F2", CultureInfo.InvariantCulture))
                                    discountPercent
                                    amount
                                    messages)
                                    .Trim ()
                        }

                    return
                        (owner,
                         quantity,
                         price,
                         percent,
                         delivery,
                         address,
                         addressError,
                         errors,
                         subtotal,
                         discount,
                         deliveryCost,
                         total,
                         canSubmit,
                         summary,
                         confirmation)
                }
        }

    /// <summary>Quantity accepted in the inclusive range 1 through 1000.</summary>
    member _.Quantity = quantity
    /// <summary>Unit price accepted in the inclusive range 0.01 through 10000.</summary>
    member _.UnitPrice = unitPrice
    /// <summary>Discount accepted in the inclusive range 0 through 50 percent.</summary>
    member _.DiscountPercent = percent
    /// <summary>Selects delivery rather than pickup.</summary>
    member _.Delivery = delivery
    /// <summary>Address required when delivery is selected.</summary>
    member _.Address = address
    /// <summary>Address error that reads the address only when delivery is selected.</summary>
    member _.AddressError = addressError
    /// <summary>Field names and validation messages for the current inputs.</summary>
    member _.Errors = errors
    /// <summary>Quantity multiplied by unit price, or zero when either numeric input is invalid.</summary>
    member _.Subtotal = subtotal
    /// <summary>Discount rounded away from zero to two places, or zero when its numeric inputs are invalid.</summary>
    member _.Discount = discount
    /// <summary>Delivery charge before validation; discounted orders of at least 100 ship free.</summary>
    member _.DeliveryCost = deliveryCost
    /// <summary>Payable total, or None when an input is invalid.</summary>
    member _.Total = total
    /// <summary>Whether the current inputs satisfy every validation rule.</summary>
    member _.CanSubmit = canSubmit
    /// <summary>Reactive pricing summary and validation messages.</summary>
    member _.Summary = summary
    /// <summary>Last accepted snapshot, cleared by Reset.</summary>
    member _.Confirmation = confirmation

    /// <summary>Restores default inputs and clears the confirmation in one batch.</summary>
    member _.Reset() =
        graph {
            batched {
                quantity.Value <- 2
                unitPrice.Value <- 25m
                percent.Value <- 0m
                delivery.Value <- false
                address.Value <- ""
                confirmation.Value <- None
            }
        }

    /// <summary>Captures the current valid order; returns false and retains the confirmation for invalid inputs.</summary>
    member _.Submit() =
        graph {
            match total.Value with
            | None -> return false
            | Some amount ->
                confirmation.Value <-
                    Some
                        { Quantity = quantity.Value
                          UnitPrice = unitPrice.Value
                          DiscountPercent = percent.Value
                          Delivery = delivery.Value
                          Address = if delivery.Value then address.Value else ""
                          Total = amount }

                return true
        }

    /// <summary>Delivers the current summary and each settled change until the subscription or model is disposed.</summary>
    member _.ObserveSummary(callback: string -> unit) : IDisposable =
        if owner.IsDisposed then
            raise (ObjectDisposedException (nameof OrderModel))

        graph {
            let observer =
                root {
                    effect {
                        let! text = summary
                        callback text
                    }
                }

            owner.Attach observer
            return observer :> IDisposable
        }

    /// <summary>Releases the model scope and its observers; repeated calls are safe.</summary>
    member _.Dispose() =
        owner.Dispose ()

    interface IDisposable with
        member this.Dispose() =
            this.Dispose ()

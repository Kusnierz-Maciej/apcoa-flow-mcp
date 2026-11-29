# Pay on Exit Findings

Everything we know about **pay-on-exit** parkings (`ctaButtonType: "pay"`) as of **2026-11-29**, what we don't
know, and what was built and then taken out. **Not supported in 2.0** (user, 2026-11-29): the start tools refuse
these parkings like any other kind they can't start (only `ctaButtonType: "startParking"` is started). This file
is the starting point when support is picked up.

## Summary

- 27 parkings on the map, **all in Great Britain**: barrier car parks at hospitals, shopping centres, stations,
  hotels, a marina.
- In the APCOA Flow web app it isn't "start a session": you **pay for a stay that has already happened**. The app
  asks for the vehicle and the **time of entry** (up to 3 days back), prices entry → now, and you pay that.
- Some car parks find the car by its plate (cameras); others don't know it ("We were not able to locate the vehicle
  in this car park.").
- The test account can't pay there: its Stripe card is `ineligible` (these parkings take only the `nmi` provider).
- What the app sends when you press PAY, and what happens next, is **unseen**.

## Where they are (sandbox `pay-on-exit-candidates`, 2026-11-29)

The Europe-wide map call (`spaces/getByBoundingBox`, 5,504 pins) gives each pin a `parkingType`:

| parkingType | pins | details `ctaButtonType` | what it is |
|---|---|---|---|
| startStop | 4,119 | `startParking` (sample of 150: 125) | normal start/stop |
| anpr | 641 | `none` | plate recognition, starts by itself |
| payOnEntry | 405 | `startParking` | GB, a normal start (pay up front) |
| unsupportedSpaceParking | 312 | `startCharging` | EV chargers |
| **payOnExit** | **27** | **`pay`** (27 of 27) | GB barrier car parks |

So the map's `parkingType: "payOnExit"` finds them in one call; no need to fetch every parking's details.

The 27 (id, name, location code):

| id | name | code |
|---|---|---|
| ae5c349d-76ac-4f13-8896-8fd20e898b46 | Horsefair Shopping Centre | 2771 |
| 1c023048-701c-4e56-a71c-368085cdb994 | Newham Hospital | 3234 |
| 557ee42e-0581-4fef-a7ad-4aeae8092d9d | Crowne Plaza Hotel | 3191 |
| c6781837-b83c-4c69-b1a5-b5b09cbaaa38 | Victoria Road, Dartford Station | 2090 |
| b9a09f5b-4486-434b-9274-7ad22e7a43fa | James Paget Hospital Visitors | 3181 |
| a3e77e16-bcdd-4118-9f3f-53fd05eec721 | Lanyon Place, Belfast | 7257 |
| a738bfc1-da6b-4f02-97af-ddfda69f1362 | Royal Devon & Exeter Hospital Patients and Visitors | 2380 |
| 3752fffe-6b88-4976-9e75-d688546e2764 | St Catherine's Walk, Carmarthen | 2735 |
| a093fb95-074a-4575-b49c-52e332d41966 | Circle Birmingham Hospital A&E Edgbaston | 1198 |
| 42045e4f-c62f-452a-ba74-d6dfe2336088 | Royal Orthopaedic Hospital | 4012 |
| 4bc6a36f-1f43-4494-8b21-d74f7644da9f | Salisbury Hospital | 2759 |
| a6b88b71-360a-4ed9-944d-52336d257cbc | St Marys Hospital - North & Main Entrance Car Park | 2053 |
| 3687e621-21dc-4eb2-af11-80b1cf4084ea | Brighton Marina | 29489 |
| e509ac18-288b-419b-96ab-aa65ff587900 | Birmingham Dental Hospital | 4010 |
| 5fcc85fb-a4ee-47aa-89bb-34589300a1c7 | Mile End Hospital | 3236 |
| 2aacbd7c-6d16-4fe7-a48e-eee78f026405, bd079fa3-3b0e-4fa9-956a-ea6e83e12959, 3fe25914-92b9-4d5b-8492-067fc3696e93, f28dca9c-843b-4ea6-893f-51c1ead0be0f, b73d7162-fdc9-4420-ade4-4eb8e6f4c2cf, f2b09e55-2950-40be-b43e-10ce515729b2, 1533b77a-c473-4747-a500-ca1dcaf4ffc4, a2a15562-a694-4a77-a3c5-19ce6246bf52, 9036567d-a5d6-4e50-8109-d35c6b621420, 92e6fa89-8b5c-44bd-98f2-27fbb0a442ae, 3326753e-389e-4b97-bfd7-2ac8aab449f6, 2ae13c9e-f6d7-45c8-acfb-f24e9a703607 | (the other 12; names in the scenario's run log) | |

## Parking details (`GET spaces/{id}`)

- `ctaButtonType: "pay"`, `sessionsStartAutomatically: false`, `parkingOverview: [{title: "Pay on exit"}]`.
- No `maxDuration`, no `defaultLengthOfStayInMinutes`, `hasLengthOfStayPreset: false`, PSP `nmi`.
- Tariff rows are in `prices[].subsections` per day type (Weekdays / Saturday / Sunday), e.g. James Paget Hospital
  Visitors: 30 minutes GBP 0.00, 2 Hours 3.00, 3 Hours 3.50, 4 Hours 4.50, 1 Day 6.50. (Our `TariffTable` reads
  `prices[].prices` only.)

## The web app's flow (Chrome, `guard.js` on, James Paget Hospital Visitors, 2026-11-29)

Nothing was written (the guard blocked nothing: no write was attempted before PAY).

1. **Details page**: "Pay on exit" badge, the tariff, and a **PAY** button (not "Start parking").
2. **PAY → "Select vehicle"** ("…to proceed with your booking").
3. **"Confirm your order"**: vehicle, location, payment method, **"Select Date and Time of Entry"**, promo code,
   "Is this a business expense?", the disclaimer "By clicking on 'Start parking', I agree to be charged the total
   amount using the selected payment method.", and a **PAY** button. With the test account: "You don't have any
   supported payment methods for this session. Please add a new payment method." (PAY disabled).
   Calls on entering this screen:
   - `GET paymentMethods?spaceId=…` → the Stripe Visa with `availability: "ineligible"`, plus `hosted-checkout`.
   - `GET companyBillingAddresses`.
   - **The lookup**: `GET prices?SpaceId&LicensePlateId&EndDate=<now>` (no start, no duration) →
     `200 {totalPrice: "GBP 0.00", canSelectStartDate: true, canSelectEndDate: false, startDate: <now>,
     endDate: <now + 30 min>, startDateLimit: <now − 3 days>, prepaymentMode: "none", requiresPrepayment: false,
     priceRequestIdentifier: …, hostedCheckoutAllowed: false}`.
4. **Entry time picker**: day (today back to 3 days ago), hour, minute. After SAVE (entry 27.11 20:45, two days back):
   `GET prices?SpaceId&LicensePlateId&StartDate=<entry>&EndDate=<now>&PriceRequestIdentifier=<from the lookup>` →
   `totalPrice: "GBP 16.20"` (Cost 16.00 + Convenience fee 0.20; VAT 20 % in `priceDetailItems`), `endDate` = now
   rounded up to the next band end. The screen shows Start, Stop (now), Duration (48h 59m), Cost, Convenience fee,
   TOTAL.
5. **PAY** (not pressed; would be the write). Unseen.

## Quotes on all 27 (sandbox, test car DEF56789, 2026-11-29 20:01 UTC)

| request | answer |
|---|---|
| no duration, no dates | `400 InvalidArguments` "Either a duration or a start and end time must be provided." |
| `Duration=0` / `3600` | mostly a post-pay quote (`prepaymentMode: none`) up to the tariff band's end: 0.00 for the first 20–30 min on 8 hospitals, else the first band (GBP 1.20–6.20) |
| 3 parkings | `400 FaBadRequest` "Unable to park for the selected duration at this location. Please check tariff board." |
| 4 parkings | `400 InvalidArguments` "We were not able to locate the vehicle in this car park." (a plate lookup) |

## The app's code (web build 26.12.1, `tools/recon/work/web/26.12.1/main.dart.js`, static)

- `ctaButtonType` picks the booking flow: `startParking` → the normal flow, `pay` → the pay-on-exit flow
  (internal class `jy`), `none` → nothing.
- The pay-on-exit flow starts at the step `payOnExitLookUp` (steps: selectLengthOfStay, fetchPriceForDuration,
  payOnExitLookUp, confirm), has zero length, no presets, **no end-date picker**, and its duration quote throws
  ("not suppurted in pay on exit" [sic]); it can set the **start** (entry) date.
- Payment mode enum: `payOnEntry` / `payOnExit`; parking types: unknownSpaceParking, unsupportedSpaceParking, anpr,
  startStop, payOnEntry, payOnExit.
- `startParking`'s body always serializes `endDate` (non-nullable); `prices` has a `TicketNumber` parameter (sent as
  null in this build); `startAnonymousParking` exists (licensePlate, paymentChoice, tariffPeriodId).
- A BLIK message: "the amount is charged when you leave"; "blik_not_supported_pay_on_exit".

## Unknowns (to answer before building)

1. **What PAY sends**: `startParking` with `startDate` = entry and `endDate` = now (a session that's already over)?
   Another endpoint? Does it carry `priceRequestIdentifier`?
2. **What happens after paying**: is there a session at all (`sessions` / history), does the barrier open by plate,
   is there a grace period to leave, what if you leave later than the paid end?
3. **Car parks that don't locate the car**: is the entry time the user picks trusted, or checked against cameras?
   What does "not able to locate the vehicle" mean for paying?
4. **Tickets**: when is `TicketNumber` used (car parks without cameras?).
5. **Payment**: these take only `nmi`; the test account's Stripe card is ineligible, so a live test needs an `nmi`
   card (adding payment methods isn't supported by the MCP) or `hosted-checkout`.
6. **Testing at all**: every behaviour needs a car in a GB car park; probably "trusted, not tested" for good.

## What was built and taken out (2026-11-29)

`docs/pay-on-exit-code.patch` restores it (`git apply docs/pay-on-exit-code.patch`, from the repo root, on the tree
it was cut from — branch `nucleus-api-adoption` after this change):

- `Text.PayOnExit` ("it's a pay-on-exit parking, and this kind of parking isn't supported yet") used by the start
  tools and `get_parking_details`; `Text.NoEndTimeNotFree`: the free tools refused `pay` parkings because a session
  with no end time costs money if it isn't ended in time, and pointed to `start_session`.
- Their unit tests (`A_pay_on_exit_parking_is_refused_as_not_supported_yet`,
  `A_free_start_on_a_pay_on_exit_parking_is_refused_because_it_has_no_end_time`,
  `GetParkingDetails_of_a_pay_on_exit_parking_says_it_isnt_supported_yet`).
- Sandbox scenario `pay-on-exit-candidates` (read-only: the map's parkingType counts, details, quotes on each `pay`
  parking) with its dated FOUND lines.

Kept in the code: the start tools start only `ctaButtonType: "startParking"`; anything else is refused ("Sessions
can't be started at … with these tools", or "not in the APCOA Flow app either" for `none`), and a running session
with no end time is listed with a reminder to end it.

## Ideas for later (not decided)

- Model it as **"pay for this stay"**, not a start: a tool that looks up the car (`prices` with `EndDate` = now),
  asks for the entry time when the car isn't found, shows the total and pays after the user confirms.
- If a pay-on-exit *start* ever exists without an end time: the free tools must not promise "free" (a free stay
  costs money if it isn't ended in time); a server-side automatic stop with storage that survives container
  restarts is in the plan's "Future improvements" (recon `docs/port-plan.md`).

# Web app endpoint catalogue (26.12.1, build 2080511414)

Generated 2026-11-27 by `tools/recon/web/endpoints.py` from `main.dart.js` (dumped from `app.apcoaflow.com`, see
[docs/RECON.md](../../../../docs/RECON.md)). [static]: read from the code, not all seen on the wire.
`{a}` = path parameter. **Params** = query string (GET) or JSON keys built inline; **Body** = keys of the request's
`toJson`; **Response** = top-level keys of the parsed model, where the extractor found it (nested models not expanded).

| Method | Path | Params | Body | Response |
|---|---|---|---|---|
| POST | `/api/v1/auth/acceptTerms` |  | pkceToken, phoneNumber, email | accessToken, refreshToken |
| POST | `/api/v1/auth/completeRegistration` |  | pkceToken, phoneNumber, email | accessToken, refreshToken |
| POST | `/api/v1/auth/setPassword` | oldPassword, password |  |  |
| POST | `/api/v1/auth/token/faToken` | faToken |  | accessToken, refreshToken, accessTokenExpiresIn |
| POST | `/api/v1/auth/token/password` |  | pkceToken, phoneNumber, dialCode, password, migratedCountryCode | termsNeedToBeAccepted, pkceToken, token, email |
| POST | `/api/v1/auth/token/sMS` |  | pkceToken, phoneNumber, authorizationCode | termsNeedToBeAccepted, pkceToken, token, email |
| POST | `/api/v1/auth/token/smsPasswordReset` |  | pkceToken, dialCode, phoneNumber, authorizationCode, password | termsNeedToBeAccepted, pkceToken, token, email |
| GET | `/api/v1/benefits` | subTypes |  |  |
| GET | `/api/v1/benefits/availableContractDetails/{a}` | contractStart, contractVoucher, promoCode, selectedSpots |  |  |
| GET | `/api/v1/benefits/availableContracts/{b}` | contractVoucher |  |  |
| GET | `/api/v1/benefits/availableSubscriptionDetails/{a}` |  |  | id, title, description, totalPrice, spaces, priceItems, allowedPSPs |
| GET | `/api/v1/benefits/avinor` |  |  | canEditVehicles, vehiclesLimit, terms, content |
| GET | `/api/v1/benefits/cPS` |  |  |  |
| DELETE | `/api/v1/benefits/cancelSubscription/{a}` |  |  |  |
| POST | `/api/v1/benefits/claimAvinor` |  | airportIcaoCode, employer, keyCardId, lastName, licensePlates |  |
| POST | `/api/v1/benefits/claimCPS` |  | employeeId, benefactorId, validator |  |
| POST | `/api/v1/benefits/claimContract/{b}` |  | paymentMethodId, voucherCode, numberOfParkingSpaces, licensePlates, employeeId, autoRenew, startDate, promoCode, contractApprovalCorrelationId, companyBillingAddressId |  |
| POST | `/api/v1/benefits/claimFeide` |  | authorizationCode, universityId, licensePlates |  |
| POST | `/api/v1/benefits/claimGeneric/{b}` | licensePlates |  |  |
| POST | `/api/v1/benefits/claimHc/{b}` | licensePlates |  |  |
| POST | `/api/v1/benefits/claimPreBooking` |  | spaceId, arrival, departure, paymentMethodId, licensePlateId, companyBillingAddressId |  |
| POST | `/api/v1/benefits/claimSubscription/{b}` |  | paymentMethodId, licensePlates, companyBillingAddressId |  |
| POST | `/api/v1/benefits/claimVoucher/{b}` | licensePlates |  |  |
| GET | `/api/v1/benefits/feide` |  |  |  |
| GET | `/api/v1/benefits/feide/{a0}` |  |  | canEditVehicles, vehiclesLimit, terms, content |
| GET | `/api/v1/benefits/getAvinorEmployerOptions/{a}` |  |  |  |
| GET | `/api/v1/benefits/hc` |  |  | canEditVehicles, vehiclesLimit, terms, content |
| GET | `/api/v1/benefits/invitation/{a}` | idType |  |  |
| POST | `/api/v1/benefits/openDoor/{a}` |  |  |  |
| GET | `/api/v1/benefits/pending/{a}` |  |  | cancelationInfo, refundAmount, adminFee, description |
| GET | `/api/v1/benefits/retrieveCancelOffer/{a}` |  |  | cancelationInfo, refundAmount, adminFee, description |
| PUT | `/api/v1/benefits/updateAutoRenew/{a}` | autoRenew |  |  |
| PUT | `/api/v1/benefits/updateLicensePlates/{a}` | licensePlates |  |  |
| PUT | `/api/v1/benefits/updatePaymentMethod/{a}` | paymentMethodId |  |  |
| GET | `/api/v1/benefits/voucher/{a}` |  |  |  |
| DELETE | `/api/v1/benefits/{a}` |  |  |  |
| GET | `/api/v1/benefits/{a}` |  |  |  |
| GET | `/api/v1/benefits/{a}/availableSubscriptions` |  |  |  |
| GET | `/api/v1/companyBillingAddresses` |  |  |  |
| POST | `/api/v1/companyBillingAddresses/create` |  | companyName, address, vatNumber, email, isDefault, countryCode |  |
| POST | `/api/v1/companyBillingAddresses/setDefault/{a}` |  |  |  |
| DELETE | `/api/v1/companyBillingAddresses/{a}` |  |  |  |
| PUT | `/api/v1/companyBillingAddresses/{a}` |  | companyName, address, vatNumber, email, countryCode |  |
| GET | `/api/v1/corporates` | query |  |  |
| POST | `/api/v1/corporates/apply` |  | benefactorId, employeeId, firstName, lastName, email | space, id, name, address, tariffCode, overviewItems, description, chargers, priceItems, canPayByInvoice, allowedPSPs, disclaimer, promocode |
| GET | `/api/v1/corporates/vehicles` | claimId |  | space, id, name, address, tariffCode, overviewItems, description, chargers, priceItems, canPayByInvoice, allowedPSPs, disclaimer, promocode |
| GET | `/api/v1/evChargers/{d}` | licensePlateId, paymentChoice, promoCode |  | space, id, name, address, tariffCode, overviewItems, description, chargers, priceItems, canPayByInvoice, allowedPSPs, disclaimer, promocode |
| GET | `/api/v1/paymentMethods` | spaceId |  |  |
| POST | `/api/v1/paymentMethods/finalizeNmiPaymentSubscription` |  | paymentToken, threeDSecureData, paymentSource, firstName, lastName, googlePayTokenType, googlePayAuthMethod |  |
| POST | `/api/v1/paymentMethods/finalizePaymentSubscription` | subscriptionId |  |  |
| POST | `/api/v1/paymentMethods/setDefault/{a}` |  |  |  |
| POST | `/api/v1/paymentMethods/setDefaultHostedCheckout` |  |  |  |
| GET | `/api/v1/paymentMethods/startNmiPaymentSubscription` |  |  |  |
| POST | `/api/v1/paymentMethods/startStripePaymentSubscription` |  |  |  |
| POST | `/api/v1/paymentMethods/startVippsPaymentSubscription` |  |  |  |
| DELETE | `/api/v1/paymentMethods/{a}` |  |  |  |
| POST | `/api/v1/payments/oneTimeStripePaymentForSession/{a}` |  |  |  |
| POST | `/api/v1/payments/payForSession/{b}` | paymentMethodId |  |  |
| POST | `/api/v1/payments/payForSubscription/{b}` | paymentMethodId |  |  |
| GET | `/api/v1/prices` | Duration, EndDate, LicensePlateId, PaymentChoice, PriceRequestIdentifier, Promocode, SpaceId, StartDate, TariffPeriodId, TicketNumber |  |  |
| GET | `/api/v1/prices/lengthOfStayPresets` | licensePlateId, sessionId, spaceId, startDate |  | presetItems, allowedPSPs |
| GET | `/api/v1/prices/preBooking` | Arrival, Departure, SpaceId |  | priceItems, totalPrice, arrival, departure, paidMinutes, maxDurationMinutes |
| GET | `/api/v1/prices/updatedPrice` | duration, endDate, priceRequestIdentifier, promoCode, sessionId, ticketNumber |  |  |
| POST | `/api/v1/receipts/resendItrust` |  | payableId, email, paymentType |  |
| GET | `/api/v1/rfids` |  |  |  |
| POST | `/api/v1/rfids` | description, serialNumber |  | id, serialNumber, description |
| DELETE | `/api/v1/rfids/{a}` |  |  | spaces, chargers, places |
| GET | `/api/v1/search` | isCharging, isParking, latitude, longitude, query, size |  | spaces, chargers, places |
| GET | `/api/v1/search/searchContractSpaces` | latitude, longitude, query, size, voucher |  | spaces |
| GET | `/api/v1/search/searchLatePaySpaces` | latitude, longitude, query, size |  | spaces |
| GET | `/api/v1/sessions` | Latitude, Longitude |  | id, status, pendingId, clientSecret, prepaymentMode, publishableKey |
| PUT | `/api/v1/sessions/applyPromoCode/{b}` |  | promoCode, spaceId, licensePlate |  |
| POST | `/api/v1/sessions/extendAnonymousParking` |  | sessionId, newEnd, promoCode | status, pendingId, clientSecret, publishableKey, chargeAmount, currency |
| GET | `/api/v1/sessions/getAnonymousPendingStatus/{a}` |  |  | status, sessionId, failureReason |
| POST | `/api/v1/sessions/openAnonymousDoor` |  | licensePlate, doorId, facilityId, sessionId |  |
| GET | `/api/v1/sessions/pending/{a}` |  |  | status, sessionId, failureReason |
| POST | `/api/v1/sessions/setAnonymousSessionEmail` | email, sessionId |  |  |
| POST | `/api/v1/sessions/startAnonymousParking` |  | spaceId, licensePlate, licensePlateCountryCode, startDate, endDate, paymentChoice, tariffPeriodId, promoCode | id, status, pendingId, clientSecret, prepaymentMode, publishableKey |
| POST | `/api/v1/sessions/startCharging` |  | chargerId, licensePlateId, paymentMethodId, paymentChoice, endDate, spaceId, promoCode, companyBillingAddressId |  |
| POST | `/api/v1/sessions/startParking` |  | spaceId, licensePlateId, startDate, endDate, paymentMethodId, paymentChoice, extendedSessionId, promoCode, priceRequestIdentifier, tariffPeriodId, companyBillingAddressId, isPreBooked | id, status, pendingId, clientSecret, prepaymentMode, publishableKey |
| POST | `/api/v1/sessions/stopCharging/{a}` |  |  |  |
| POST | `/api/v1/sessions/stopParking/{a}` |  |  | status, sessionId, failureReason |
| POST | `/api/v1/sessions/updateParkingDuration` |  | sessionId, newEnd, paymentMethodId, promoCode | status, sessionId, failureReason |
| GET | `/api/v1/sessionsHistory` | end, page, paymentStatus, sessionType, since, size |  |  |
| GET | `/api/v1/sessionsHistory/anonymous/batch/{a}` |  |  |  |
| GET | `/api/v1/sessionsHistory/anonymous/{a}` |  |  |  |
| GET | `/api/v1/sessionsHistory/{a}` |  |  |  |
| GET | `/api/v1/spaces/facility/{a}` | priceOptions |  |  |
| GET | `/api/v1/spaces/facility/{a}/location/{b}` | priceOptions |  |  |
| GET | `/api/v1/spaces/getByBoundingBox` | NELatitude, NELongitude, SWLatitude, SWLongitude, Zoom |  |  |
| GET | `/api/v1/spaces/{b}` | priceOptions |  |  |
| GET | `/api/v1/subscriptionsHistory` | page, size |  |  |
| GET | `/api/v1/subscriptionsHistory/{a}` |  |  |  |
| POST | `/api/v1/users/acceptTerms` | ids |  | terms |
| PUT | `/api/v1/users/addOrRefreshPushToken` |  |  | parkingEndingReminder, parkingSessions, evSessions, benefits, receiptAsEmail, isMarketingOptIn |
| DELETE | `/api/v1/users/closeAccount` | latitude, longitude |  | success, closeAccountRejectReasons |
| GET | `/api/v1/users/features/{a}` | SpaceId, VehicleId |  | featureId, enabled, matchedCohorts |
| GET | `/api/v1/users/notificationsSetting` |  |  | parkingEndingReminder, parkingSessions, evSessions, benefits, receiptAsEmail, isMarketingOptIn |
| GET | `/api/v1/users/profile` |  |  | userId, firstName, lastName, phoneNumber, email, address, status, loginMethods, preferredLanguage, isMarketingOptIn, isTelematicsOptIn, termsToAccept |
| GET | `/api/v1/users/settings` |  |  |  |
| GET | `/api/v1/users/terms` |  |  | terms |
| PUT | `/api/v1/users/updateAutoPaymentLimitSetting` | currency, maxAmount |  |  |
| PUT | `/api/v1/users/updateEmail` |  |  |  |
| PUT | `/api/v1/users/updateLanguage` |  |  |  |
| PUT | `/api/v1/users/updateName` | firstName, lastName |  |  |
| PUT | `/api/v1/users/updateNotificationsSetting` |  |  | parkingEndingReminder, parkingSessions, evSessions, benefits, receiptAsEmail, isMarketingOptIn |
| POST | `/api/v1/users/upsertUserDevice` |  | deviceId, deviceModel, appVersion, operatingSystem, osVersion | terms |
| GET | `/api/v1/vehicles` |  |  |  |
| POST | `/api/v1/vehicles/create` |  | countryCode, licensePlate, description, validTo, companyName, claimId, companyBillingAddressId, forceCreate, isDefault | id, details |
| GET | `/api/v1/vehicles/licensePlateConflicts` |  |  |  |
| PATCH | `/api/v1/vehicles/updateAnprAutoPayment/{c}` | enable, forceEnable |  |  |
| PUT | `/api/v1/vehicles/updateCompanyBillingAddress/{b}` | companyBillingAddressId |  |  |
| PUT | `/api/v1/vehicles/updateDescription/{b}` |  |  |  |
| PUT | `/api/v1/vehicles/updateValidity/{a}` |  | validUntil |  |
| POST | `/api/v1/vehicles/validateLicensePlate` | countryCode, licensePlate |  | status, licensePlate, options, optionDetails, message |
| DELETE | `/api/v1/vehicles/{a}` |  |  |  |
| PUT | `/api/v1/vehicles/{a}` |  | countryCode, licensePlate, description |  |
| POST | `/api/v2/payments/oneTimeVippsPaymentForSession/{a}` |  |  |  |
| GET | `/api/v2/sessionsHistory/anonymous` | countryCode, licensePlate |  | pkceToken, loginType, migratedCountryCode |
| POST | `/api/v3/auth/initialize` | dialCode, phoneNumber |  | pkceToken, loginType, migratedCountryCode |
| POST | `/api/v3/auth/requestPasswordReset` | dialCode, phoneNumber |  | pkceToken, loginType, migratedCountryCode |
| POST | `/api/v3/auth/resendOtp` | dialCode, phoneNumber |  | pkceToken, loginType, migratedCountryCode |

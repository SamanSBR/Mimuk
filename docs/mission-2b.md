# Mission 2B: Listing lifecycle

## Implemented

- Sellers can save a draft, submit a draft or rejected listing for review, edit eligible details, reserve a published item, release a reservation, mark a held item sold, or archive an open listing.
- Editing a published listing sends it back through listing review. Pending-review, sold and archived listings cannot be edited from seller controls.
- Administrators retain the existing approval and rejection flow. Rejection reasons are visible to the owning seller.
- Confirmed checkout marks the listing sold. Checkout payment takes a PostgreSQL advisory lock for the listing and rechecks its current state, so two open orders cannot both confirm against the same published listing.
- Public browse, details, checkout and public media continue to require `Published`; reserved, sold, archived, draft, pending and rejected listings are hidden.
- Existing numeric listing status values stay stable. `Unpublished` remains a legacy persisted value; new archive actions use `Archived`.

## Lifecycle decisions

`Reserved` is a seller-managed hold. It stays private until the seller releases it, marks it sold, or archives it. Checkout does not create a reservation: the current checkout has no expiration or cancellation workflow to safely release one. Confirmed checkout moves a published listing directly to `Sold`.

Saving a draft permits incomplete listing content, while a category remains necessary because listings have a required category relationship. Submission keeps the existing required title, description, positive price, fixed-price method, active category and approved seller checks.

## Scope and verification

Media features were not extended. No deployment or remote push was performed. Mission 2B.1 verification and hardening results are in [mission-2b1-verification.md](mission-2b1-verification.md).

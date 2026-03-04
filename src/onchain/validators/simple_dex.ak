use aiken/cbor
use aiken/collection/list
use aiken/collection/pairs
use aiken/crypto.{VerificationKeyHash}
use cardano/address.{Address, Credential, Script, VerificationKey}
use cardano/assets.{AssetName, PolicyId}
use cardano/certificate.{Certificate, RegisterCredential}
use cardano/transaction.{
  DatumHash, InlineDatum, Input, NoDatum, Output, OutputReference, Spend,
  Transaction, find_input, placeholder,
}

pub type TokenId {
  policy_id: PolicyId,
  asset_name: AssetName,
}

pub type Datum {
  owner: VerificationKeyHash,
  //Try with Multisig later
  destination: Address,
  offer: TokenId,
  ask: TokenId,
  price: Int,
}

pub type Redeemer {
  Buy(Int)
  Cancel
}

validator simple_dex {
  spend(
    _datum: Option<Datum>,
    _redeemer: Redeemer,
    own_ref: OutputReference,
    self: Transaction,
  ) {
    expect Some(input) = find_input(self.inputs, own_ref)
    let credential = input.output.address.payment_credential
    pairs.has_key(self.withdrawals, credential)
  }

  withdraw(_redeemer: Data, account: Credential, self: Transaction) {
    let script_inputs =
      self.inputs
        |> list.filter(
            fn(input) { input.output.address.payment_credential == account },
          )
    script_inputs
      |> list.all(
          fn(input) {
            expect InlineDatum(input_datum) = input.output.datum
            expect order: Datum = input_datum

            expect Some(input_redeemer) =
              self.redeemers |> pairs.get_first(Spend(input.output_reference))
            expect redeemer: Redeemer = input_redeemer

            when redeemer is {
              Cancel -> list.has(self.extra_signatories, order.owner)

              Buy(output_index) -> {
                expect Some(output) = list.at(self.outputs, output_index)
                let input_tag: Data =
                  input.output_reference |> cbor.serialise |> crypto.blake2b_256

                //check if there is an output going to seller
                let is_sent_to_destination = output.address == order.destination

                //check if there is a datum tag that matches the input being consumed
                //check that output contains the correct payment
                let is_correct_datum_tag =
                  when output.datum is {
                    InlineDatum(d) -> d == input_tag
                    _ -> False
                  }
                //token type
                //amount (>=)
                let is_payment_sufficient =
                  assets.quantity_of(
                    output.value,
                    order.ask.policy_id,
                    order.ask.asset_name,
                  ) >= order.price

                // and that datum tag matches the utxo
                and {
                  is_sent_to_destination?,
                  is_correct_datum_tag?,
                  is_payment_sufficient?,
                }
              }
            }
          },
        )
  }

  // TODO: Improve publish handler — currently anyone can register/deregister the stake credential.
  // Better: check that a specific admin key signed the tx (e.g. list.has(self.extra_signatories, admin_key))
  // so only the contract owner can manage the stake credential. Could also allow UnregisterCredential
  // with the same admin check, for cleanup if needed.
  publish(_redeemer: Data, certificate: Certificate, _self: Transaction) {
    when certificate is {
      RegisterCredential { .. } -> True
      _ -> False
    }
  }

  else(_) {
    False
  }
}

// Tests //

//Test Utils

fn mock_script_hash() -> ByteArray {
  #"deadbeef"
}

fn mock_script_credential() -> Credential {
  Script(mock_script_hash())
}

fn mock_script_address() -> Address {
  Address {
    payment_credential: mock_script_credential(),
    stake_credential: Some(address.Inline(mock_script_credential())),
  }
}

fn mock_wallet_address(pkh: ByteArray) -> Address {
  Address { payment_credential: VerificationKey(pkh), stake_credential: None }
}

fn mock_utxo() -> OutputReference {
  OutputReference { transaction_id: #"0000", output_index: 0 }
}

fn mock_order(owner_hash: ByteArray, destination: Address) -> Datum {
  Datum {
    owner: owner_hash,
    destination,
    offer: TokenId { policy_id: #"aa", asset_name: #"bb" },
    ask: TokenId { policy_id: #"cc", asset_name: #"dd" },
    price: 100,
  }
}

fn mock_input(utxo: OutputReference, order: Datum) -> Input {
  Input {
    output_reference: utxo,
    output: Output {
      address: mock_script_address(),
      value: assets.from_asset(#"aa", #"bb", 50),
      datum: InlineDatum(order),
      reference_script: None,
    },
  }
}

// Spend Tests (forwarding check)

test spend_forwards_when_withdrawal_present() {
  let utxo = mock_utxo()
  let order = mock_order("000", mock_wallet_address("000"))
  let input = mock_input(utxo, order)

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      withdrawals: [Pair(mock_script_credential(), 0)],
    }

  simple_dex.spend(Some(order), Cancel, utxo, tx)
}

test spend_fails_without_withdrawal() fail {
  let utxo = mock_utxo()
  let order = mock_order("000", mock_wallet_address("000"))
  let input = mock_input(utxo, order)

  let tx = Transaction { ..placeholder, inputs: [input], withdrawals: [] }

  simple_dex.spend(Some(order), Cancel, utxo, tx)
}

// Withdraw Cancel Tests

test withdraw_successful_cancel() {
  let owner_hash = "000"
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, mock_wallet_address(owner_hash))
  let input = mock_input(utxo, order)

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      extra_signatories: [owner_hash],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Cancel
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_cancel_wrong_signer() fail {
  let owner_hash = "000"
  let thief_hash = "001"
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, mock_wallet_address(owner_hash))
  let input = mock_input(utxo, order)

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      extra_signatories: [thief_hash],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Cancel
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

// Withdraw Buy Tests

test withdraw_successful_buy() {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)
  let tag: Data = utxo |> cbor.serialise |> crypto.blake2b_256

  let payment_output =
    Output {
      address: destination,
      value: assets.from_asset(#"cc", #"dd", 100),
      datum: InlineDatum(tag),
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(0)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_buy_with_overpayment() {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)
  let tag: Data = utxo |> cbor.serialise |> crypto.blake2b_256

  let payment_output =
    Output {
      address: destination,
      value: assets.from_asset(#"cc", #"dd", 150),
      datum: InlineDatum(tag),
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(0)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_buy_insufficient_payment() fail {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)
  let tag: Data = utxo |> cbor.serialise |> crypto.blake2b_256

  let payment_output =
    Output {
      address: destination,
      value: assets.from_asset(#"cc", #"dd", 99),
      datum: InlineDatum(tag),
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(0)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_buy_wrong_destination() fail {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let wrong_destination = mock_wallet_address("fff")
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)
  let tag: Data = utxo |> cbor.serialise |> crypto.blake2b_256

  let payment_output =
    Output {
      address: wrong_destination,
      value: assets.from_asset(#"cc", #"dd", 100),
      datum: InlineDatum(tag),
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(0)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_buy_wrong_token() fail {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)
  let tag: Data = utxo |> cbor.serialise |> crypto.blake2b_256

  let payment_output =
    Output {
      address: destination,
      value: assets.from_asset(#"ee", #"ff", 100),
      datum: InlineDatum(tag),
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(0)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_buy_wrong_output_index() fail {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)
  let tag: Data = utxo |> cbor.serialise |> crypto.blake2b_256

  let payment_output =
    Output {
      address: destination,
      value: assets.from_asset(#"cc", #"dd", 100),
      datum: InlineDatum(tag),
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(1)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_buy_no_datum() fail {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)

  let payment_output =
    Output {
      address: destination,
      value: assets.from_asset(#"cc", #"dd", 100),
      datum: NoDatum,
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(0)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_buy_wrong_datum_tag() fail {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)
  let wrong_tag: Data = "fake" |> cbor.serialise |> crypto.blake2b_256

  let payment_output =
    Output {
      address: destination,
      value: assets.from_asset(#"cc", #"dd", 100),
      datum: InlineDatum(wrong_tag),
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(0)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

test withdraw_buy_datum_hash_instead_of_inline() fail {
  let owner_hash = "000"
  let destination = mock_wallet_address(owner_hash)
  let utxo = mock_utxo()
  let order = mock_order(owner_hash, destination)
  let input = mock_input(utxo, order)

  let payment_output =
    Output {
      address: destination,
      value: assets.from_asset(#"cc", #"dd", 100),
      datum: DatumHash(#"abcd"),
      reference_script: None,
    }

  let tx =
    Transaction {
      ..placeholder,
      inputs: [input],
      outputs: [payment_output],
      redeemers: [
        Pair(
          Spend(utxo),
          {
            let d: Data = Buy(0)
            d
          },
        ),
      ],
    }

  simple_dex.withdraw(Void, mock_script_credential(), tx)
}

using BitcoinCash.Core;
using BitcoinCash.Core.DataEncoders;

namespace BitcoinCash.Models
{
    // Sending fungible CashTokens. A token send runs its own pipeline (BaseTokenSend) that
    // shares the steps of a BCH send that do not depend on what is being sent: the fee
    // calculation, the signing key, the inputs, the signatures and the broadcast
    public partial class Wallet
    {
        /// <summary>
        /// Send fungible CashTokens to the specified address. The wallet must also hold a small
        /// amount of BCH to pay the transaction fee
        /// </summary>
        /// <param name="sendTo">A token-aware BCH address (starts with "z") - the recipient of this send</param>
        /// <param name="sendAmount">The number of tokens to send, in display units (the same units as FungibleToken.DisplayBalance)</param>
        /// <param name="tokenId">The token category (token id) in hex, as found in FungibleToken.Category</param>
        public async Task Send(string sendTo, decimal sendAmount, string tokenId)
        {
            _tokenSendAll = false;

            await BaseTokenSend([new() { To = sendTo, Amount = sendAmount }], tokenId);
        }

        /// <summary>
        /// Send one fungible CashToken to multiple addresses in a single transaction. The wallet
        /// must also hold a small amount of BCH to pay the transaction fee
        /// </summary>
        /// <param name="sends">The list of recipients and how many tokens each should receive. Each address must be
        /// token-aware (starts with "z") and each amount is in display units (the same units as FungibleToken.DisplayBalance).
        /// The currency of each send is ignored</param>
        /// <param name="tokenId">The token category (token id) in hex, as found in FungibleToken.Category</param>
        public async Task SendToMany(List<Send> sends, string tokenId)
        {
            _tokenSendAll = false;

            await BaseTokenSend(sends, tokenId);
        }

        /// <summary>
        /// Send the wallet's entire balance of one fungible CashToken to the specified address.
        /// The wallet must also hold a small amount of BCH to pay the transaction fee
        /// </summary>
        /// <param name="sendTo">A token-aware BCH address (starts with "z") - the recipient of this send</param>
        /// <param name="tokenId">The token category (token id) in hex, as found in FungibleToken.Category</param>
        public async Task SendAll(string sendTo, string tokenId)
        {
            _tokenSendAll = true;

            await BaseTokenSend([new() { To = sendTo }], tokenId);
        }

        private async Task BaseTokenSend(List<Send> sends, string tokenId)
        {
            _sendAll = false;
            _donateToDev = false;
            _devDonation = 0;
            _sends = sends;
            _tokenId = tokenId;

            VerifyTokenSend();
            SetAddress();
            SetTokenSendAmount();
            SetTokenSendUtxos();
            Create();
            Inputs();
            TokenOutputs();
            Sign();
            await Broadcast();
            TokenCleanup();
        }

        /// <summary>
        /// The number of satoshis placed in each token output. Every output must hold enough
        /// BCH to be worth spending, and a token output needs more than a plain one because it is larger
        /// </summary>
        private const long TokenDustSats = 1000;

        private bool _tokenSendAll;
        private long _tokenSendAmount;
        private List<long> _tokenSendAmounts = [];
        private long _tokenChange;
        private long _bchChange;
        private string? _tokenId;
        private uint? _tokenChangeIndex;

        /// <summary>
        /// The utxos that hold fungible tokens of the category being sent. Utxos that also hold
        /// an NFT are left alone, because spending one here would destroy the NFT
        /// </summary>
        private List<utxo> _tokenUtxos => utxos?
            .Where(u => u.token_data != null
                        && u.token_data.nft == null
                        && u.token_data.amount > 0
                        && u.token_data.category == _tokenId)
            .ToList() ?? [];

        /// <summary>
        /// One token output per recipient, plus one for token change if there is any
        /// </summary>
        private int _tokenOutputCount => _sends!.Count + (_tokenChange > 0 ? 1 : 0);

        private void VerifyTokenSend()
        {
            if (string.IsNullOrWhiteSpace(_tokenId))
                throw new Exception("Cannot send tokens without a token id");

            if (_sends == null || _sends.Count == 0)
                throw new Exception("There are no sends to broadcast");

            foreach (var send in _sends)
            {
                if (send == null || string.IsNullOrWhiteSpace(send.To) || (!_tokenSendAll && send.Amount == null))
                    throw new Exception("Improperly formed Send");

                if (!IsTokenAware(send.To))
                    throw new Exception("Tokens can only be sent to a token-aware address (starts with \"z\")");
            }

            if (_tokenUtxos.Count == 0)
                throw new Exception("There are no tokens to send");
        }

        private void SetTokenSendAmount()
        {
            var balance = _tokenUtxos.Sum(u => u.token_data!.amount);

            _tokenSendAmounts = _tokenSendAll
                ? [balance]
                : [.. _sends!.Select(s => GetTokenBaseUnits(s.Amount!.Value))];

            _tokenSendAmount = 0;

            foreach (var amount in _tokenSendAmounts)
            {
                if (amount > balance - _tokenSendAmount)
                    throw new Exception("Insufficient token balance");

                _tokenSendAmount += amount;
            }
        }

        /// <summary>
        /// Convert an amount in display units into the token's indivisible base units
        /// </summary>
        private long GetTokenBaseUnits(decimal displayAmount)
        {
            if (displayAmount <= 0)
                throw new Exception("Token send amount must be greater than zero");

            var places = FungibleTokens?
                .FirstOrDefault(ft => ft.Category == _tokenId)?
                .DecimalPlaces
                ?? throw new Exception("The token's decimal places are unknown, so the send amount cannot be converted. Fetch the wallet again");

            decimal baseUnits;

            try
            {
                baseUnits = displayAmount;

                for (var i = 0; i < Math.Clamp(places, 0, 28); i++)
                    baseUnits *= 10;
            }
            catch (OverflowException)
            {
                throw new Exception("Insufficient token balance");
            }

            if (baseUnits != decimal.Truncate(baseUnits))
                throw new Exception($"Token send amount has more than the {places} decimal places this token supports");

            if (baseUnits > long.MaxValue)
                throw new Exception("Insufficient token balance");

            return (long)baseUnits;
        }

        private void SetTokenSendUtxos()
        {
            _utxos = [];

            // oldest first, with unconfirmed last, the same as a BCH send
            foreach (var utxo in _tokenUtxos.OrderBy(u => u.height <= 0).ThenBy(u => Math.Abs(u.height)))
            {
                if (!_tokenSendAll && _utxos.Sum(u => u.token_data!.amount) >= _tokenSendAmount)
                    break;

                _utxos.Add(utxo);
            }

            _tokenChange = _utxos.Sum(u => u.token_data!.amount) - _tokenSendAmount;

            var category = uint256.Parse(_tokenId!);

            long tokenOutputBytes = 0;

            for (var i = 0; i < _sends!.Count; i++)
            {
                var toScript = BitcoinAddress.Create(GetCashAddr(_sends[i].To), _network).ScriptPubKey;

                tokenOutputBytes += GetOutputBytes(toScript, new TokenData(category, _tokenSendAmounts[i]));
            }

            if (_tokenChange > 0)
                tokenOutputBytes += GetOutputBytes(_address!.ScriptPubKey, new TokenData(category, _tokenChange));

            var tokenDust = _tokenOutputCount * TokenDustSats;

            foreach (var utxo in _bchUtxos!.OrderBy(u => u.height <= 0).ThenBy(u => Math.Abs(u.height)))
            {
                if (_utxos.Sum(u => u.value) >= tokenDust + GetFee(_utxos.Count, tokenOutputBytes + P2pkhOutputBytes))
                    break;

                _utxos.Add(utxo);
            }

            var available = _utxos.Sum(u => u.value) - tokenDust;

            if (available < GetFee(_utxos.Count, tokenOutputBytes))
                throw new Exception("Insufficient BCH to pay the transaction fee");

            _bchChange = SetFeeAndGetChange(available, tokenOutputBytes);
        }

        private void TokenOutputs()
        {
            _tokenChangeIndex = null;
            _changeIndex = null;

            var category = uint256.Parse(_tokenId!);
            var dustMoney = new Money(TokenDustSats, MoneyUnit.Satoshi);

            for (var i = 0; i < _sends!.Count; i++)
            {
                var toAddress = BitcoinAddress.Create(GetCashAddr(_sends[i].To), _network);

                _transaction!.Outputs.Add(dustMoney, toAddress.ScriptPubKey, new TokenData(category, _tokenSendAmounts[i]));
            }

            if (_tokenChange > 0)
            {
                _tokenChangeIndex = (uint)_transaction!.Outputs.Count;
                _transaction.Outputs.Add(dustMoney, _address!.ScriptPubKey, new TokenData(category, _tokenChange));
            }

            if (_bchChange > 0)
            {
                _changeIndex = (uint)_transaction!.Outputs.Count;
                _transaction.Outputs.Add(new Money(_bchChange, MoneyUnit.Satoshi), _address!.ScriptPubKey);
            }
        }

        private void TokenCleanup()
        {
            var txHash = _transaction!.GetHash().ToString();
            LastTxId = txHash;

            var bchValue = _bchValue;
            var height = _utxos!.Any(u => u.height <= 0) ? -1 : 0;

            foreach (var utxo in _utxos!)
                utxos!.RemoveAll(u => u.tx_hash == utxo.tx_hash && u.tx_pos == utxo.tx_pos);

            if (_tokenChangeIndex != null)
            {
                utxos!.Add(new utxo
                {
                    address = _address!.ToString(),
                    height = height,
                    tx_hash = txHash,
                    tx_pos = _tokenChangeIndex.Value,
                    value = TokenDustSats,
                    token_data = new token_data { category = _tokenId, amount = _tokenChange }
                });

                _tokenChangeIndex = null;
            }

            if (_changeIndex != null)
            {
                utxos!.Add(new utxo
                {
                    address = _address!.ToString(),
                    height = height,
                    tx_hash = txHash,
                    tx_pos = _changeIndex.Value,
                    value = _bchChange
                });

                _changeIndex = null;
            }

            var token = FungibleTokens?.FirstOrDefault(ft => ft.Category == _tokenId);

            if (token != null)
            {
                token.Balance -= _tokenSendAmount;

                if (token.Balance <= 0)
                    FungibleTokens!.Remove(token);
            }

            Value = Balance * bchValue / Constants.SatoshiMultiplier;
        }

        /// <summary>
        /// The CashTokens held by a utxo in the form the transaction signer needs, or null if it holds none
        /// </summary>
        private static TokenData? GetTokenData(utxo utxo)
        {
            if (utxo.token_data == null)
                return null;

            if (utxo.token_data.nft != null)
                throw new Exception("Spending utxos that hold NFTs is not supported");

            return new TokenData(uint256.Parse(utxo.token_data.category!), utxo.token_data.amount);
        }

        private static bool IsTokenAware(string address)
        {
            try
            {
                var type = CashAddr.Decode(GetCashAddr(address)).Type;

                return type is CashAddrType.TokenP2PKH or CashAddrType.TokenP2SH;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

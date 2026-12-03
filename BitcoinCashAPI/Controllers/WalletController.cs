using BitcoinCash.API.Services.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace BitcoinCash.API.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class WalletController(IKeyService keyService, IWalletService walletService) : ControllerBase
    {
        private readonly IKeyService _keyService = keyService;
        private readonly IWalletService _walletService = walletService;
        private const int MaxTokenBalanceAddresses = 100;
        private const int TokenBalanceAddressesPerCall = 10;

        [HttpGet]
        public async Task<IActionResult> Get(string key, string addresses, string currency)
        {
            if (!_keyService.IsValid(key))
                return StatusCode(StatusCodes.Status402PaymentRequired);

            await _keyService.CheckForPayments();

            var addressList = addresses.Split(',').ToList();

            var wallets = await _walletService.GetWalletInfo(addressList, currency);

            return wallets != null ? Ok(wallets) : StatusCode(StatusCodes.Status500InternalServerError);
        }

        [HttpPost]
        [Route("GetBalances")]
        public async Task<IActionResult> GetBalances(string key, [FromForm] string addresses)
        {
            if (!_keyService.IsValid(key))
                return StatusCode(StatusCodes.Status402PaymentRequired);

            var addressList = addresses.Split(',').ToList();

            var balances = await _walletService.GetWalletBalances(addressList);

            return balances != null ? Ok(balances) : StatusCode(StatusCodes.Status500InternalServerError);
        }

        [HttpPost]
        [Route("GetTokenBalances")]
        public async Task<IActionResult> GetTokenBalances(string key, [FromForm] string addresses, [FromForm] string tokenId)
        {
            tokenId = tokenId.Trim();

            if (tokenId.Length != 64 || !tokenId.All(Uri.IsHexDigit))
                return BadRequest("tokenId must be a 64 character hex token category");

            var addressList = addresses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

            if (addressList.Count == 0)
                return BadRequest("At least one address is required");

            if (addressList.Count > MaxTokenBalanceAddresses)
                return BadRequest($"No more than {MaxTokenBalanceAddresses} addresses can be checked at a time");

            var calls = (int)Math.Ceiling(addressList.Count / (double)TokenBalanceAddressesPerCall);

            if (!_keyService.IsValid(key, calls))
                return StatusCode(StatusCodes.Status402PaymentRequired);

            var balances = await _walletService.GetTokenBalances(addressList, tokenId);

            return balances != null ? Ok(balances) : StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}